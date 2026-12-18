using System;
using System.IO;
using System.Collections.Generic;

sealed partial class Volume {
    readonly bool lazy;
    Entry directoryTree;
    readonly object indexLock=new object();
    readonly HashSet<uint> extentIDs=new HashSet<uint>(),attributeIDs=new HashSet<uint>();
    readonly Dictionary<Tuple<Entry,long>,byte[]> cache=new Dictionary<Tuple<Entry,long>,byte[]>();
    // A very large open directory must fit as a unit for WinFsp marker seeks.
    // Other listings are discarded oldest first. Active cursors retain their arrays.
    sealed class Snapshot {
        public uint Id;
        public int Internal;
        public Entry[] Rows;
    }
    readonly LinkedList<Snapshot> recent=new LinkedList<Snapshot>();
    readonly Dictionary<uint,LinkedListNode<Snapshot>> loaded=new Dictionary<uint,LinkedListNode<Snapshot>>();
    int cachedRows;
    internal int RowBudget=200000;
    internal int CachedRows {get{return cachedRows;}}
    byte[] Page(Entry tree,long offset,int length,bool sequential=false) {
        var key=Tuple.Create(tree,offset);
        byte[] b;
        if(cache.TryGetValue(key,out b) && b.Length==length) return b;
        // Only batch catalog pages after consecutive leaf links. Keep following
        // actual links and validating every page, including on fragmented trees.
        if(sequential) {
            int count=(int)Math.Min(131072/length,(tree.Size-offset)/length);
            if(count>1) {
                byte[] batch=null;
                try {batch=Read(tree,offset,count*length);}
                catch(IOException) { /* A later page may be unreadable. Retry only the requested one. */ }
                if(batch!=null) {
                    if(cache.Count+count>256) cache.Clear();
                    for(int i=0;i<count;i++) {
                        var page=new byte[length];
                        Buffer.BlockCopy(batch,i*length,page,0,length);
                        cache[Tuple.Create(tree,offset+(long)i*length)]=page;
                    }
                    return cache[key];
                }
            }
        }
        b=Read(tree,offset,length);
        if(cache.Count>=256) cache.Clear();
        cache[key]=b;
        return b;
    }
    void Records(Entry tree,int min,uint id,Action<byte[],int,int,long> visit) {
        if(!lazy) { Leaves(tree,min,visit);return; }
        if(tree.Size!=0) Range(tree,min,4,id,visit);
    }
    // Large folders can have thousands of catalog leaves allocated in a
    // different order from their names. Use index separators as hints only.
    // Read nearby pages together; Range still follows and checks the leaf chain.
    Dictionary<uint,byte[]> Prefetch(uint wanted,byte[] head,int n) {
        uint root=U32(head,16);
        int height=U16(head,14);
        if(root==0 || height<2 || height>32) return null;
        var pending=new Stack<Tuple<uint,int>>();
        var seen=new HashSet<uint>();
        var pages=new List<uint>();
        int limit=96*1024*1024/n;
        pending.Push(Tuple.Create(root,height));
        while(pending.Count>0) {
            var next=pending.Pop();
            uint node=next.Item1;
            if(node==0 || node>=directoryTree.Size/n || !seen.Add(node)) return null;
            if(next.Item2==1) {pages.Add(node);continue;}
            if(seen.Count-pages.Count>1024) return null;
            var b=Page(directoryTree,(long)node*n,n);
            int count=U16(b,10);
            if(b[8]!=0 || count==0 || count>=n/4) return null;
            uint prior=0;
            for(int i=0;i<count;i++) {
                int a=U16(b,n-2-2*i),z=U16(b,n-4-2*i);
                if(a<14 || a+6>z || z>n-2*(count+1)) return null;
                uint id=U32(b,a+2);
                if(id>wanted) break;
                int p=a+2+(((U32(head,52)&4)!=0)?U16(b,a):U16(head,34));
                if(p+4>z) return null;
                uint child=U32(b,p);
                if(id<wanted) prior=child;
                else pending.Push(Tuple.Create(child,next.Item2-1));
                if(pending.Count+seen.Count>limit+1024) return null;
            }
            if(prior!=0) pending.Push(Tuple.Create(prior,next.Item2-1));
            if(pages.Count>=limit) break;
        }
        if(pages.Count<32 || pages.Count>limit) return null;
        pages.Sort();
        var result=new Dictionary<uint,byte[]>(pages.Count);
        for(int i=0;i<pages.Count;) {
            int end=i+1;
            while(end<pages.Count && pages[end]-pages[end-1]<=3 &&
                pages[end]-pages[i]<524288/n) end++;
            int length=(int)(pages[end-1]-pages[i]+1)*n;
            var batch=Read(directoryTree,(long)pages[i]*n,length);
            for(int j=i;j<end;j++) {
                var page=new byte[n];
                Buffer.BlockCopy(batch,(int)(pages[j]-pages[i])*n,page,0,n);
                result.Add(pages[j],page);
            }
            i=end;
        }
        return result;
    }
    // Descend just before the first matching ID. A folder may span several
    // leaves and its first record can precede a separator with the same ID.
    void Range(Entry tree,int minimum,int keyOffset,uint wanted,Action<byte[],int,int,long> visit,bool large=false) {
        byte[] head=Page(tree,0,64);
        int n=U16(head,32),height=U16(head,14);
        Require(head[8]==1 && n>=minimum && (n&(n-1))==0 && height<=32,"Invalid tree header");
        uint node=U32(head,16);
        if(node==0) {node=U32(head,24);height=1;}
        var seen=new HashSet<uint>();
        uint prev=0;
        int sequential=0;
        Dictionary<uint,byte[]> hints=null;
        if(large) {
            try {hints=Prefetch(wanted,head,n);}
            catch(IOException) { /* Fall back to the required pages alone. */ }
        }
        while(node!=0) {
            Require(node<tree.Size/n && seen.Add(node),"Invalid tree node or cycle");
            long offset=(long)node*n;
            byte[] b;
            if(hints==null || !hints.TryGetValue(node,out b))
                b=Page(tree,offset,n,tree==directoryTree && sequential>=2);
            else hints.Remove(node);
            int count=U16(b,10);
            bool leaf=b[8]==255;
            Require((leaf?height==1:(b[8]==0 && height>1)) && count>0 && count<n/4 &&
                (prev==0 || U32(b,4)==prev),"Invalid tree depth or sibling link");
            uint child=0;
            for(int i=0;i<count;i++) {
                int start=U16(b,n-2-2*i),end=U16(b,n-4-2*i);
                Require(start>=14 && start+keyOffset+4<=end && end<=n-2*(count+1),"Bad record bounds");
                uint id=U32(b,start+keyOffset);
                if(leaf) {
                    if(id>wanted) return;
                    if(id==wanted) visit(b,start,end,offset);
                } else {
                    if(i!=0 && id>=wanted) break;
                    int p=start+2+(((U32(head,52)&4)!=0)?U16(b,start):U16(head,34));
                    Require(p+4<=end,"Invalid index key");
                    child=U32(b,p);
                }
            }
            if(leaf) {
                prev=node;node=U32(b,0);
                sequential=node==prev+1?sequential+1:0;
            }
            else {Require(child!=0,"Missing child node");node=child;height--;}
        }
    }
    void LoadFolder(uint id,Entry parent) {
        Range(directoryTree,4096,2,id,delegate(byte[] b,int a,int end,long off) {
            Require(a+10<=end,"Short catalog record");
            var entry=ParseRecord(b,a,end,off);
            if(entry!=null && parent!=null) Link(parent,entry);
        },parent!=null && parent.ChildCount>=4096);
    }
    public Entry[] Listing(Entry e) {
        lock(indexLock) {
            if(!lazy) {
                if(e.Listing==null) {
                    var array=new Entry[e.Children.Count];
                    e.Children.Values.CopyTo(array,0);
                    e.Listing=array;
                }
                return e.Listing;
            }
            LinkedListNode<Snapshot> hit;
            if(loaded.TryGetValue(e.Id,out hit)) {
                recent.Remove(hit);recent.AddFirst(hit);
                e.InternalCount=hit.Value.Internal;
                return hit.Value.Rows;
            }
            while(recent.Count>0 && (recent.Count>=256 || cachedRows+(long)e.ChildCount>RowBudget)) Evict();
            e.InternalCount=0;
            try {
                LoadFolder(e.Id,e);
                var rows=new Entry[e.Children.Count];
                e.Children.Values.CopyTo(rows,0);
                if(e!=privateFiles) ResolveLinks(rows);
                while(recent.Count>0 && cachedRows+(long)rows.Length>RowBudget) Evict();
                loaded.Add(e.Id,recent.AddFirst(new Snapshot {Id=e.Id,Internal=e.InternalCount,Rows=rows}));
                cachedRows+=rows.Length;
                return rows;
            } catch {
                // A failed read must not leave a partial directory behind on retry.
                foreach(var child in e.Children.Values) nodes.Remove(child.Id);
                throw;
            } finally {e.ReleaseIndex();}
        }
    }
    void Evict() {
        var old=recent.Last.Value;
        recent.RemoveLast();loaded.Remove(old.Id);
        cachedRows-=old.Rows.Length;
        foreach(var child in old.Rows) nodes.Remove(child.Id);
    }
    public void EnsureChildren(Entry e) {if(lazy && e.Directory) Listing(e);}
}

using System;
using System.IO;
using System.Collections.Generic;

sealed partial class Volume {
    readonly bool lazy;
    Entry directoryTree;
    readonly object indexLock=new object();
    readonly HashSet<uint> folders=new HashSet<uint>(),extentIDs=new HashSet<uint>(),attributeIDs=new HashSet<uint>();
    readonly Dictionary<Tuple<Entry,long>,byte[]> cache=new Dictionary<Tuple<Entry,long>,byte[]>();
    readonly Dictionary<uint,string> failedFolders=new Dictionary<uint,string>();
    byte[] Page(Entry tree,long offset,int length) {
        var key=Tuple.Create(tree,offset);
        byte[] b;
        if(cache.TryGetValue(key,out b) && b.Length==length) return b;
        b=Read(tree,offset,length);
        if(cache.Count>=256) cache.Clear();
        cache[key]=b;
        return b;
    }
    void Records(Entry tree,int min,uint id,Action<byte[],int,int,long> visit) {
        if(!lazy) { Leaves(tree,min,visit);return; }
        if(tree.Size!=0) Range(tree,min,4,id,visit);
    }
    // Descend just before the first matching ID. A folder may span several
    // leaves and its first record can precede a separator with the same ID.
    void Range(Entry tree,int minimum,int keyOffset,uint wanted,Action<byte[],int,int,long> visit) {
        byte[] head=Page(tree,0,64);
        int n=U16(head,32),height=U16(head,14);
        Require(head[8]==1 && n>=minimum && (n&(n-1))==0 && height<=32,"Invalid tree header");
        uint node=U32(head,16);
        if(node==0) {node=U32(head,24);height=1;}
        var seen=new HashSet<uint>();
        uint prev=0;
        while(node!=0) {
            Require(node<tree.Size/n && seen.Add(node),"Invalid tree node or cycle");
            long offset=(long)node*n;
            byte[] b=Page(tree,offset,n);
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
            if(leaf) {prev=node;node=U32(b,0);}
            else {Require(child!=0,"Missing child node");node=child;height--;}
        }
    }
    void LoadFolder(uint id,Entry parent) {
        Range(directoryTree,4096,2,id,delegate(byte[] b,int a,int end,long off) {
            Require(a+10<=end,"Short catalog record");
            var entry=ParseRecord(b,a,end,off);
            if(entry!=null && parent!=null) Link(parent,entry);
        });
    }
    public void EnsureChildren(Entry e) {
        if(!lazy || !e.Directory) return;
        lock(indexLock) {
            if(folders.Contains(e.Id)) return;
            string error;
            if(failedFolders.TryGetValue(e.Id,out error)) throw new IOException(error);
            try {LoadFolder(e.Id,e);folders.Add(e.Id);}
            catch(Exception ex) {failedFolders[e.Id]=ex.Message;throw;}
        }
    }
}

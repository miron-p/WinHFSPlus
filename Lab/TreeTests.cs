using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;

static class TreeTests {
    static void Check(bool ok,string s) {if(!ok) throw new Exception("Workspace test failed: "+s);}
    static void Reject(TreeEditor e,Action<Draft> f) {
        var before=((MemoryStream)e.Disk).ToArray();
        bool rejected=false;
        try {e.Change(f);}
        catch(InvalidDataException) {rejected=true;}
        catch(NoSpace) {rejected=true;}
        Check(rejected && !e.Failed && ((MemoryStream)e.Disk).ToArray().SequenceEqual(before),"rejection changed the volume");
    }
    static void CheckTree(TreeEditor e) {
        var v=e.View;
        var cat=v.Read(v.CatalogFork,0,(int)v.CatalogFork.Size);
        int root=(int)Journal.Get(cat,16),pages=(int)(Journal.Get(cat,36)-Journal.Get(cat,40));
        var visited=new HashSet<int>();
        var objects=new HashSet<uint>();var threads=new HashSet<uint>();
        var children=new Stack<Tuple<int,int>>();
        children.Push(Tuple.Create(root,(int)Journal.Get(cat,14,2)));
        while(children.Count!=0) {
            var n=children.Pop();int node=n.Item1,level=n.Item2,start=node*4096;
            Check(node>0 && node<pages && visited.Add(node) && (cat[248+node/8]&(128>>(node%8)))!=0,"node map");
            Check(cat[start+9]==level && cat[start+8]==(level==1?255:0),"node type");
            int count=(int)Journal.Get(cat,start+10,2);
            Check(count>0,"empty data node");
            for(int i=1;i<=count;i++) {
                int k=start+(int)Journal.Get(cat,start+4096-2*i,2);
                int len=2+(int)Journal.Get(cat,k,2),data=k+len;
                uint id=(uint)Journal.Get(cat,k+2);
                if(level>1) {
                    int child=(int)Journal.Get(cat,data);
                    Check(cat.Skip(k).Take(len).SequenceEqual(cat.Skip(child*4096+14).Take(len)),"separator key");
                    children.Push(Tuple.Create(child,level-1));
                } else if(Journal.Get(cat,data,2)>=3) {
                    var r=v.ById(id);
                    int chars=(int)Journal.Get(cat,data+8,2);
                    Check(threads.Add(id) && r.Parent==Journal.Get(cat,data+4) &&
                        Encoding.BigEndianUnicode.GetString(cat,data+10,chars*2).Normalize()==r.Name,"thread record");
                } else {
                    uint key=(uint)Journal.Get(cat,data+8);
                    var r=v.ById(key);
                    Check(objects.Add(key) && r.Parent==id,"object record");
                    if(r.Directory) Check(Journal.Get(cat,data+4)==v.All.Count(x=>x.Parent==key),"folder valence");
                }
            }
        }
        Check(visited.Count==pages-1 && objects.SetEquals(threads) && objects.Count==v.All.Count(),"all catalog references");
    }
    static void Interrupt(string stage) {
        var bytes=TreeLab.Sample();
        var e=new TreeEditor(new MemoryStream(bytes));
        var original=e.View.Free;
        e.Log.AfterBarrier=delegate(string s){if(s==stage) throw new IOException("injected");};
        try {e.Change(d=>d.Resize(19,16384));throw new Exception("Fault was missed");}
        catch(IOException ex) {Check(ex.Message=="injected" && e.Failed,"failed transaction must stop writes");}
        if(stage=="commit" || stage=="home") {
            try {new TreeEditor(new MemoryStream(bytes));throw new Exception("Pending journal accepted");}
            catch(InvalidDataException) {}
        } else {
            var reopened=new TreeEditor(new MemoryStream(bytes));
            Check(reopened.View.ById(19).Size==(stage=="payload"?25:16384),"crash boundary size");
            Check(reopened.View.Free==original-(stage=="payload"?0:12288),"crash boundary allocation");
            CheckTree(reopened);
        }
    }
    sealed class CountReads : MemoryStream {
        public int Reads;
        public CountReads(byte[] data):base(data,false) {}
        public override int Read(byte[] data,int at,int count) {
            Reads++;return base.Read(data,at,count);
        }
    }
    static void CheckLargeDirectory() {
        // Read-only parser fixture. Relocate a multi-level catalog into spare blocks.
        var disk=TreeLab.Sample();
        var rows=new List<CatalogRow>();
        rows.Add(CatalogRow.New(2,1,"Root",true,3800000000));
        rows.Add(CatalogRow.New(18,2,"Large",true,3800000000));
        Journal.Put(rows[1].Body,4,5000);
        for(uint i=0;i<5000;i++) rows.Add(CatalogRow.New(i+20,18,"File"+i.ToString("D5"),false,3800000000));
        const int offset=317*4096,capacity=640,h=1024+272;
        var tree=CatalogTree.Build(rows,CatalogTree.Header(capacity,true),capacity);
        tree.CopyTo(disk,offset);
        Journal.Put(disk,h,capacity*4096,8);Journal.Put(disk,h+12,capacity);
        Journal.Put(disk,h+16,317);Journal.Put(disk,h+20,capacity);
        var stream=new CountReads(disk);
        var lazy=new Volume(stream,0,disk.Length,true){RowBudget=100};
        var all=new Volume(new MemoryStream(disk,false),0);
        var list=lazy.Listing(lazy.Find(@"\Large"));
        Check(list.Length==5000 && list.Select(e=>e.Name).SequenceEqual(all.Find(@"\Large").Children.Keys),"large catalog order");
        Check(stream.Reads<80,"catalog reads were not batched");
        Console.WriteLine("PASS | 5,000-file indexed catalog matches full scan in "+stream.Reads+" reads");
        var old=list[123];
        Check(lazy.Listing(lazy.Root).Length==1 && lazy.CachedRows==1,"evict oversized listing");
        Check(lazy.Find(@"\Large\File00123").Id==old.Id && lazy.CachedRows==5000,"reopen oversized listing");
        Check(list[123]==old,"cursor survives eviction");
        Console.WriteLine("PASS | bounded listing cache, reload, active cursor");
    }
    public static void Run() {
        CheckLargeDirectory();
        var stream=new MemoryStream(TreeLab.Sample());
        var e=new TreeEditor(stream);
        long free=e.View.Free;
        uint a=0,b=0,c=0;
        e.Change(d=>a=d.Create("\\A",true));
        e.Change(d=>b=d.Create("\\A\\B",true));
        e.Change(d=>c=d.Create("\\A\\B\\Caf\u00e9.txt",false));
        Reject(e,d=>d.Move(a,"\\A\\B\\cycle",false));
        Reject(e,d=>d.Delete(b));
        Reject(e,d=>d.Delete(2));
        Reject(e,d=>d.Create("\\A\\B\\CAFE\u0301.txt",false));
        Reject(e,d=>d.Create("\\.journal",false));
        Reject(e,d=>d.Move(c,"\\Documents\\Welcome.txt",false));
        Reject(e,d=>d.Resize(c,free+1));
        Reject(e,d=>d.Resize(c,-1));
        e.Change(d=>d.Write(c,0,new byte[]{1,2,3,4}));
        uint blocker=0;
        e.Change(d=>blocker=d.Create("\\blocker",false));
        e.Change(d=>d.Resize(blocker,4096));
        e.Change(d=>d.Write(c,8200,new byte[]{5,6,7}));
        Check(e.View.ById(c).Runs.Count==2,"fragment growth");
        e.Change(d=>d.Resize(c,2));
        e.Change(d=>d.Resize(c,9000));
        var data=e.View.Read(e.View.ById(c),0,9000);
        Check(data[0]==1 && data[1]==2 && data.Skip(2).All(x=>x==0),"regrowth zero fill");
        e.Change(d=>d.Move(c,"\\A\\B\\Report.txt",false));
        e.Change(d=>d.Move(b,"\\Documents\\Archive",false));
        Check(e.View.Find("\\Documents\\Archive\\Report.txt").Id==c,"move subtree");
        e.Change(d=>d.Move(c,"\\A\\Other.txt",false));
        e.Change(d=>d.Move(c,"\\A\\OTHER.txt",false));
        Check(e.View.ById(c).Name=="OTHER.txt","case-only rename");
        e.Change(d=>d.Move(c,"\\blocker",true));
        Check(e.View.ById(blocker)==null && e.View.Find("\\blocker").Id==c,"replace file");
        foreach(uint id in new[]{c,b,a}) e.Change(d=>d.Delete(id));
        Check(e.View.Free==free,"reclaimed blocks");
        var ids=new List<uint>();
        for(int i=0;i<45;i++) e.Change(d=>ids.Add(d.Create("\\Documents\\file"+i,false)));
        Check(Journal.Get(e.View.Read(e.View.CatalogFork,0,20),14,2)>1,"multi-leaf tree");
        CheckTree(new TreeEditor(stream));
        var demand=new Volume(stream,0,stream.Length,true);
        for(int i=0;i<ids.Count;i++) Check(demand.Find("\\Documents\\file"+i).Id==ids[i],"indexed directory lookup");
        foreach(uint id in ids) e.Change(d=>d.Delete(id));
        CheckTree(new TreeEditor(stream));
        Check(Journal.Get(e.View.Read(e.View.CatalogFork,0,20),14,2)==1,"index collapse");
        foreach(var stage in new[]{"payload","commit","home","checkpoint"}) Interrupt(stage);
        Console.WriteLine("PASS | grow, shrink, zero fill, reclaim, create, delete, rename, move, replace, collision, cycle, no space, B-tree split/collapse, interrupted resize");
    }
}

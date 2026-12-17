using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;

// Preserve the catalog record bodies, rebuilding keys, thread records,
// allocation map, sibling links and index separators in the existing fork.
sealed class CatalogRow {
    public uint Id,Parent;
    public string Name;
    public byte[] Body;
    public bool Dir {get{return Body.Length==88;}}
    public bool PrivateFolder {get{return Dir && Parent==2 && (Name==".HFS+ Private Directory Data\r" || Name=="\0\0\0\0HFS+ Private Data");}}
    public bool Reserved {get{return Id==2 || PrivateFolder || (Parent==2 && (Name==".journal" || Name==".journal_info_block"));}}
    public void Stamp(uint t,bool content) {
        if(content) Journal.Put(Body,16,t);
        Journal.Put(Body,20,t);
    }
    public static CatalogRow New(uint id,uint parent,string name,bool dir,uint now) {
        var row=new CatalogRow {Id=id,Parent=parent,Name=name,Body=new byte[dir?88:248]};
        var b=row.Body;
        Journal.Put(b,0,dir?1:2,2);
        Journal.Put(b,2,dir?0:2,2);
        Journal.Put(b,8,id);
        for(int p=12;p<=24;p+=4) Journal.Put(b,p,now);
        Journal.Put(b,32,501);Journal.Put(b,36,20);
        Journal.Put(b,42,dir?0x41ed:0x81a4,2);
        return row;
    }
}

static class CatalogTree {
    const int N=4096;
    sealed class Key {
        public uint Parent;
        public string Name;
        public byte[] Bytes;
        public int Length;
        public Key(byte[] record) {Bytes=record;Length=2+(int)Journal.Get(record,0,2);}
        public Key Separator(int node) {
            var b=new byte[Length+4];Array.Copy(Bytes,b,Length);
            Journal.Put(b,Length,node);return new Key(b);
        }
        public Key(uint parent,string name,byte[] body) {
            Parent=parent;Name=name.Normalize(NormalizationForm.FormD);
            Journal.Check(Name.Length<=255,"Name too long after decomposition");
            Length=8+2*Name.Length;
            Bytes=new byte[Length+body.Length];
            Journal.Put(Bytes,0,Length-2,2);Journal.Put(Bytes,2,parent);
            Journal.Put(Bytes,6,Name.Length,2);
            Encoding.BigEndianUnicode.GetBytes(Name).CopyTo(Bytes,8);body.CopyTo(Bytes,Length);
        }
    }
    public static byte[] Header(int nodes,bool catalog) {
        var b=new byte[N];
        b[8]=1;Journal.Put(b,10,3,2);
        Journal.Put(b,32,N,2);Journal.Put(b,34,catalog?516:10,2);
        Journal.Put(b,36,nodes);Journal.Put(b,40,nodes-1);
        Journal.Put(b,46,N);b[51]=(byte)(catalog?0xcf:0);
        Journal.Put(b,52,catalog?6:2);
        Journal.Put(b,N-2,14,2);Journal.Put(b,N-4,120,2);
        Journal.Put(b,N-6,248,2);Journal.Put(b,N-8,N-8,2);
        b[248]=128;
        return b;
    }
    public static byte[] Build(IEnumerable<CatalogRow> input,byte[] header,int capacity) {
        var records=new List<Key>();
        foreach(var r in input) {
            var name=r.Name.Normalize(NormalizationForm.FormD);
            var thread=new byte[10+2*name.Length];
            Journal.Put(thread,0,r.Dir?3:4,2);Journal.Put(thread,4,r.Parent);
            Journal.Put(thread,8,name.Length,2);Encoding.BigEndianUnicode.GetBytes(name).CopyTo(thread,10);
            records.Add(new Key(r.Parent,name,r.Body));
            records.Add(new Key(r.Id,"",thread));
        }
        // Only the restricted filename subset accepted by TreeEditor is editable.
        records.Sort((a,b)=>a.Parent!=b.Parent?a.Parent.CompareTo(b.Parent):
            String.CompareOrdinal(a.Name.Replace('\0','\uffff').ToLowerInvariant(),b.Name.Replace('\0','\uffff').ToLowerInvariant()));
        return Pack(records,header,capacity,N);
    }
    public static byte[] Auxiliary(IEnumerable<byte[]> entries,byte[] header,int capacity) {
        return Pack(entries.Select(b=>new Key(b)).ToList(),header,capacity,header.Length);
    }
    static byte[] Pack(List<Key> records,byte[] header,int capacity,int N) {
        // The fork may have many preallocated empty nodes. Stage just the
        // live prefix and its node map, leaving free nodes unreferenced.
        var tree=new byte[N];
        header.CopyTo(tree,0);
        Array.Clear(tree,248,N-8-248);
        Journal.Put(tree,20,records.Count);Journal.Put(tree,24,1);
        if(records.Count==0) {
            Array.Clear(tree,14,18);tree[248]=128;Journal.Put(tree,40,capacity-1);return tree;
        }
        int next=1,height=0;
        while(true) {
            int first=next;
            height++;
            var parents=new List<Key>();
            for(int i=0;i<records.Count;) {
                if(next>=capacity) throw new NoSpace("Catalog fork is full");
                int node=next++,p=checked(node*N),used=14,count=0;
                if(tree.Length<p+N) Array.Resize(ref tree,checked((int)Math.Min((long)capacity*N,2L*tree.Length)));
                parents.Add(records[i].Separator(node));
                if(node!=first) {
                    Journal.Put(tree,p+4,node-1);
                    Journal.Put(tree,p-N,node);
                }
                tree[p+8]=(byte)(height==1?255:0);tree[p+9]=(byte)height;
                while(i<records.Count && used+records[i].Bytes.Length+2*(count+2)<=N) {
                    Journal.Put(tree,p+N-2*(++count),used,2);
                    var record=records[i++].Bytes;
                    record.CopyTo(tree,p+used);used+=record.Length;
                }
                Journal.Check(count>0,"Record cannot fit catalog node");
                Journal.Put(tree,p+N-2*(count+1),used,2);Journal.Put(tree,p+10,count,2);
            }
            if(height==1) Journal.Put(tree,28,next-1);
            if(parents.Count==1) break;
            records=parents;
        }
        Array.Resize(ref tree,checked(next*N));
        Journal.Put(tree,14,height,2);Journal.Put(tree,16,next-1);
        Journal.Put(tree,40,capacity-next);
        for(int i=0;i<next;i++) tree[248+i/8]|=(byte)(128>>(i%8));
        return tree;
    }
}

sealed class NoSpace : IOException {
    public NoSpace(string message) : base(message) {}
}

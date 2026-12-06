using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace Pisces
{
    // The immutable index stays in one byte array. Strings are decoded only for the
    // current lookup. Reverse lists contain edge numbers rather than copies of words.
    internal sealed class MorphIndex
    {
        const string Revision="378144f64df58c78db5245af19d16a511ccecf3a";
        const string SourceHash="5920edacc1888b14464fc5cd96beea0a721221d56d1dc0e49de22f4c7c537c50";
        const int SourceBytes=8169109;
        internal static readonly string Cache=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Pisces","Morphology","en-v1.bin");
        static readonly object gate=new object();
        static Task<MorphIndex> shared;
        readonly byte[] bytes;
        readonly int wordCount,edgeCount,wordOffsets,wordData,edgeData,byBase,byAffix;
        readonly string[] affixes,positions;

        static string Hash(byte[] data)
        {
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(data)).Replace("-","").ToLowerInvariant();
        }
        internal static Task<MorphIndex> Open()
        {
            lock(gate)
            {
                if(shared==null || shared.IsFaulted || shared.IsCanceled)shared=Task.Run(()=>Prepare(Cache));
                return shared;
            }
        }
        internal static async Task<MorphIndex> Prepare(string path)
        {
            if(File.Exists(path) && new FileInfo(path).Length==8306708)
            {
                var stored=File.ReadAllBytes(path);
                if(Hash(stored)==IndexHash)return new MorphIndex(stored);
            }
            string tail="/eng/eng.derivational.v1.tsv";
            var urls=new[]{
                UpdateMirror.Asset(SourceHash,"eng.derivational.v1.tsv"),
                "https://raw.githubusercontent.com/kbatsuren/MorphyNet/"+Revision+tail,
                "https://cdn.jsdelivr.net/gh/kbatsuren/MorphyNet@"+Revision+tail};
            byte[] source=null;
            using(var http=new HttpClient(new HttpClientHandler{AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate}) {
                Timeout=TimeSpan.FromSeconds(35),MaxResponseContentBufferSize=SourceBytes })
            {
                for(int i=0;i<urls.Length;i++)
                {
                    try
                    {
                        using(var cts=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(i==0 ? 15 : 35)))
                        using(var response=await http.GetAsync(urls[i],cts.Token).ConfigureAwait(false))
                        {
                            response.EnsureSuccessStatusCode();
                            var data=await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                            if(data.Length==SourceBytes && Hash(data)==SourceHash){source=data;break;}
                        }
                    }
                    catch(HttpRequestException) { }
                    catch(TaskCanceledException) { }
                    catch(IOException) { }
                }
            }
            if(source==null)throw new IOException("未能下载或校验英语构词库");
            byte[] packed=Build(source);
            if(Hash(packed)!=IndexHash)throw new InvalidDataException("构词索引校验失败");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using(var input=typeof(MorphIndex).Assembly.GetManifestResourceStream("Pisces.Morph.Notice"))
            using(var notice=new MemoryStream())
            {
                input.CopyTo(notice);
                Publish(Path.Combine(Path.GetDirectoryName(path),"NOTICE.txt"),notice.ToArray());
            }
            Publish(path,packed);
            return new MorphIndex(packed);
        }
        static void Publish(string path,byte[] data)
        {
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                File.WriteAllBytes(temp,data);
                try
                {
                    if(File.Exists(path))File.Replace(temp,path,null);
                    else File.Move(temp,path);
                }
                catch(IOException)
                {
                    if(!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(data))throw;
                }
            }
            finally{if(File.Exists(temp))File.Delete(temp);}
        }
        const string IndexHash="4312776e221fe7ad546a7f3046f4b62d757d8369efb313d0860ce03436fa0c72";
        struct Edge
        {
            public int derived,basis;
            public ushort affix;
            public byte before,after;
        }
        static int Intern(Dictionary<string,int> table,string value)
        {
            int id;
            if(!table.TryGetValue(value,out id)){id=table.Count;table.Add(value,id);}
            return id;
        }
        // Sort by word, preserving IDs in the edge lists via a single remapping pass.
        internal static byte[] Build(byte[] source)
        {
            var words=new Dictionary<string,int>(StringComparer.Ordinal);
            var aff=new Dictionary<string,int>(StringComparer.Ordinal);
            var pos=new Dictionary<string,int>(StringComparer.Ordinal);
            var rows=new List<Edge>(225131);
            using(var reader=new StreamReader(new MemoryStream(source),Encoding.UTF8))
            {
                string line;
                while((line=reader.ReadLine())!=null)
                {
                    var v=line.Split('\t');
                    string form=v[5]=="prefix" ? v[4]+"-" : "-"+v[4];
                    rows.Add(new Edge {basis=Intern(words,v[0]),derived=Intern(words,v[1]),
                        affix=checked((ushort)Intern(aff,form)),before=checked((byte)Intern(pos,v[2])),after=checked((byte)Intern(pos,v[3]))});
                }
            }
            var sorted=words.Keys.OrderBy(w=>w,StringComparer.Ordinal).ToArray();
            var ids=new int[sorted.Length];
            for(int i=0;i<sorted.Length;i++)ids[words[sorted[i]]]=i;
            var edges=rows.Select(e=>{e.derived=ids[e.derived];e.basis=ids[e.basis];return e;})
                .OrderBy(e=>e.derived).ThenBy(e=>e.basis).ThenBy(e=>e.affix).ThenBy(e=>e.before).ThenBy(e=>e.after).ToArray();
            using(var output=new MemoryStream())
            using(var writer=new BinaryWriter(output))
            {
                writer.Write(Encoding.ASCII.GetBytes("PM01"));writer.Write(sorted.Length);writer.Write(edges.Length);
                int offset=0;
                foreach(var word in sorted){writer.Write(offset);offset+=Encoding.UTF8.GetByteCount(word);}
                writer.Write(offset);
                foreach(var word in sorted)writer.Write(Encoding.UTF8.GetBytes(word));
                foreach(var table in new[]{aff,pos}){
                    writer.Write(table.Count);
                    foreach(var pair in table.OrderBy(p=>p.Value))writer.Write(pair.Key);
                }
                foreach(var e in edges){writer.Write(e.derived);writer.Write(e.basis);writer.Write(e.affix);writer.Write(e.before);writer.Write(e.after);}
                foreach(int i in Enumerable.Range(0,edges.Length).OrderBy(n=>edges[n].basis))writer.Write(i);
                foreach(int i in Enumerable.Range(0,edges.Length).OrderBy(n=>edges[n].affix))writer.Write(i);
                return output.ToArray();
            }
        }
        internal MorphIndex(byte[] data)
        {
            bytes=data;
            using(var reader=new BinaryReader(new MemoryStream(data)))
            {
                if(Encoding.ASCII.GetString(reader.ReadBytes(4))!="PM01")throw new InvalidDataException();
                wordCount=reader.ReadInt32();edgeCount=reader.ReadInt32();wordOffsets=12;
                wordData=wordOffsets+4*(wordCount+1);
                reader.BaseStream.Position=wordData+Int(wordOffsets+4*wordCount);
                affixes=ReadLabels(reader);positions=ReadLabels(reader);
                edgeData=(int)reader.BaseStream.Position;
                byBase=edgeData+edgeCount*12;byAffix=byBase+edgeCount*4;
                if(byAffix+edgeCount*4!=data.Length)throw new InvalidDataException();
            }
        }
        static string[] ReadLabels(BinaryReader reader)
        {
            var labels=new string[reader.ReadInt32()];
            for(int i=0;i<labels.Length;i++)labels[i]=reader.ReadString();
            return labels;
        }
        int Int(int at){return BitConverter.ToInt32(bytes,at);}
        internal string Word(int id)
        {
            int start=Int(wordOffsets+id*4);
            return Encoding.UTF8.GetString(bytes,wordData+start,Int(wordOffsets+(id+1)*4)-start);
        }
        internal int Find(string word)
        {
            int lo=0,hi=wordCount;
            while(lo<hi){int mid=lo+(hi-lo)/2;int cmp=String.CompareOrdinal(Word(mid),word);if(cmp==0)return mid;if(cmp<0)lo=mid+1;else hi=mid;}
            return -1;
        }
        int EdgeAt(int order,int i){return edgeData+12*(order==0 ? i : Int(order+i*4));}
        int Key(int order,int at){return order==byAffix ? BitConverter.ToUInt16(bytes,at+8) : Int(at+(order==byBase ? 4 : 0));}
        IEnumerable<int> Range(int id,int order)
        {
            if(id<0)yield break;
            int lo=0,hi=edgeCount;
            while(lo<hi){int mid=lo+(hi-lo)/2;if(Key(order,EdgeAt(order,mid))<id)lo=mid+1;else hi=mid;}
            for(int i=lo;i<edgeCount;i++){int at=EdgeAt(order,i);if(Key(order,at)!=id)yield break;yield return at;}
        }
        internal IEnumerable<int> Parents(string word){return Range(Find(word),0);}
        internal string Base(int at){return Word(Int(at+4));}
        internal string Derived(int at){return Word(Int(at));}
        internal string Form(int at){return affixes[BitConverter.ToUInt16(bytes,at+8)];}
        internal string Pos(int at){return positions[bytes[at+11]];}
        internal IEnumerable<string> Children(string basis){return Range(Find(basis),byBase).Select(at=>Word(Int(at)));}
        internal IEnumerable<int> AffixEdges(string form){return Range(Array.IndexOf(affixes,form),byAffix);}
        internal IEnumerable<string> WithAffix(string form){return AffixEdges(form).Select(Derived);}
    }
}

using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Pisces
{
    internal static class PracticeRuntime
    {
        internal static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Pisces","Practice");
        const string Version="en-1.1.7-r1";
        static readonly object installGate=new object();
        static Task<string> installing;
        static Action<string> observers;
        static string latestStatus;

        // Installation belongs to the app. Each recording owns only its wait and UI callbacks.
        internal static async Task<string> ForRecording(Action<string> status,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Task<string> work;
            lock(installGate)
            {
                if(installing==null || installing.IsCompleted)
                {
                    latestStatus=null;
                    installing=StartInstall();
                }
                work=installing;
                observers+=status;
                if(latestStatus!=null)status(latestStatus);
            }
            try
            {
                var canceled=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using(token.Register(()=>canceled.TrySetResult(true)))
                {
                    await Task.WhenAny(work,canceled.Task).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    return await work.ConfigureAwait(false);
                }
            }
            finally {lock(installGate)observers-=status;}
        }
        static Task<string> StartInstall()
        {
            var task=Task.Run(()=>Prepare(Root,ReportInstall,CancellationToken.None));
            // The last window can close before a network failure is delivered.
            task.ContinueWith(t=>t.Exception.Handle(e=>true),CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            return task;
        }
        static void ReportInstall(string message)
        {
            lock(installGate)
            {
                latestStatus=message;
                if(observers!=null)observers(message);
            }
        }

        static Stream Resource(string name)
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceStream("Pisces.Practice."+name);
        }

        static void RefreshWorker(string dir)
        {
            string path=Path.Combine(dir,"practice_worker.py");
            string script;
            using(var reader=new StreamReader(Resource("py")))script=reader.ReadToEnd();
            if(File.Exists(path) && File.ReadAllText(path)==script)return;
            string pending=path+".new";
            File.WriteAllText(pending,script,new UTF8Encoding(false));
            if(File.Exists(path))File.Replace(pending,path,null);
            else File.Move(pending,path);
        }

        // The caller serializes installations and scoring. A completed directory is published by rename.
        internal static async Task<string> Prepare(string root,Action<string> status,CancellationToken token)
        {
            if(!Environment.Is64BitOperatingSystem)throw new InvalidOperationException("离线跟读需要 64 位 Windows。");
            string ready=Path.Combine(root,Version);
            if(Directory.Exists(ready)){RefreshWorker(ready);return ready;}
            string stage=ready+".partial";
            Directory.CreateDirectory(stage);
            string packages=Path.Combine(stage,"packages");
            string models=Path.Combine(stage,"cache","models","zipa-small-crctc-500k");
            Directory.CreateDirectory(models);
            using(var client=new HttpClient { Timeout=Timeout.InfiniteTimeSpan })
            using(var reader=new StreamReader(Resource("lock")))
            {
                string[] assets=reader.ReadToEnd().Trim().Split('\n');
                for(int i=0;i<assets.Length;i++)
                {
                    token.ThrowIfCancellationRequested();
                    string[] item=assets[i].Trim().Split('|');
                    string done=Path.Combine(stage,"."+item[1]+".done");
                    string temp=Path.Combine(stage,item[1]+".download");
                    if(!File.Exists(done))
                    {
                        await Fetch(client,item[2],item[1],temp,delegate(int pct) {
                            status("首次下载 · "+(item[0]=="model" ? "语音模型" : "评测组件")+" "+(i+1)+"/"+assets.Length+(pct>=0 ? " · "+pct+"%" : ""));
                        },token).ConfigureAwait(false);
                        if(item[0]=="python" || item[0]=="wheel")
                            Extract(temp,item[0]=="python" ? stage : packages,token);
                        else File.Copy(temp,Path.Combine(models,item[0]=="model" ? "model.q4.onnx" : "tokens.txt"),true);
                        File.WriteAllText(done,"");
                    }
                    File.Delete(temp);
                }
            }
            File.WriteAllText(Path.Combine(stage,"python313._pth"),"python313.zip\r\n.\r\npackages\r\n",Encoding.ASCII);
            RefreshWorker(stage);
            token.ThrowIfCancellationRequested();
            File.Delete(Path.Combine(stage,"asset.download")); // Incomplete download left by an older version.
            Directory.Move(stage,ready);
            return ready;
        }

        static string MirrorUrl(string url,string hash)
        {
            string name=Path.GetFileName(new Uri(url).AbsolutePath);
            return string.IsNullOrEmpty(name) ? null : UpdateMirror.Asset(hash,name);
        }

        static async Task Fetch(HttpClient client,string url,string hash,string file,Action<int> progress,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(File.Exists(file) && HashMatches(file,hash))return;
            progress(-1);
            string mirror=MirrorUrl(url,hash);
            if(mirror!=null)
            {
                try
                {
                    await FetchFrom(client,mirror,hash,file,progress,token,true).ConfigureAwait(false);
                    return;
                }
                catch(Exception ex)
                {
                    token.ThrowIfCancellationRequested();
                    if(!(ex is HttpRequestException || ex is InvalidDataException || ex is IOException))throw;
                }
            }
            await FetchFrom(client,url,hash,file,progress,token,false).ConfigureAwait(false);
        }

        static async Task FetchFrom(HttpClient client,string url,string hash,string file,Action<int> progress,CancellationToken token,bool mirror)
        {
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(mirror ? TimeSpan.FromMinutes(2) : TimeSpan.FromMinutes(5));
                for(int attempt=0;;attempt++)
                {
                    try
                    {
                        await Transfer(client,url,file,progress,deadline.Token,mirror).ConfigureAwait(false);
                        if(!HashMatches(file,hash))throw new InvalidDataException("下载校验失败，请再试一次。");
                        return;
                    }
                    catch(Exception ex)
                    {
                        token.ThrowIfCancellationRequested();
                        if(ex is InvalidDataException)File.Delete(file);
                        if(deadline.IsCancellationRequested)throw new IOException(new Uri(url).Host+" 下载超时，进度已保留。",ex);
                        if(!(ex is HttpRequestException || ex is InvalidDataException || ex is IOException || ex is TaskCanceledException))throw;
                        if(mirror || attempt!=0)
                        {
                            if(ex is InvalidDataException)throw;
                            throw new IOException(new Uri(url).Host+" 下载中断，进度已保留。请检查网络后重试。",ex);
                        }
                    }
                    await Task.Delay(350,token).ConfigureAwait(false);
                }
            }
        }

        static bool HashMatches(string file,string hash)
        {
            using(var input=File.OpenRead(file))
            using(var sha=SHA256.Create())
                return String.Equals(BitConverter.ToString(sha.ComputeHash(input)).Replace("-",""),hash,StringComparison.OrdinalIgnoreCase);
        }

        static async Task Transfer(HttpClient client,string url,string file,Action<int> progress,CancellationToken token,bool mirror)
        {
            long offset=File.Exists(file) ? new FileInfo(file).Length : 0;
            using(var request=new HttpRequestMessage(HttpMethod.Get,url))
            using(var headerTimeout=mirror ? CancellationTokenSource.CreateLinkedTokenSource(token) : null)
            {
                if(headerTimeout!=null)headerTimeout.CancelAfter(TimeSpan.FromSeconds(8));
                if(offset>0)request.Headers.Range=new RangeHeaderValue(offset,null);
                using(var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,headerTimeout!=null ? headerTimeout.Token : token).ConfigureAwait(false))
                {
                    if(response.StatusCode==HttpStatusCode.RequestedRangeNotSatisfiable)
                        throw new InvalidDataException("下载位置已失效，请重试。");
                    response.EnsureSuccessStatusCode();
                    long? total=response.Content.Headers.ContentLength;
                    if(response.StatusCode==HttpStatusCode.PartialContent)
                    {
                        var range=response.Content.Headers.ContentRange;
                        if(range==null || range.Unit!="bytes" || range.From!=offset || !range.To.HasValue || !range.Length.HasValue)
                            throw new InvalidDataException("下载位置不一致，请重试。");
                        total=range.Length;
                    }
                    else offset=0; // The origin may ignore Range and return the whole asset.
                    using(var input=await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using(token.Register(input.Dispose))
                    using(var output=new FileStream(file,offset>0 ? FileMode.Append : FileMode.Create,FileAccess.Write,FileShare.Read))
                    {
                        var buffer=new byte[81920];
                        int read,last=-10;
                        while((read=await input.ReadAsync(buffer,0,buffer.Length,token).ConfigureAwait(false))!=0)
                        {
                            output.Write(buffer,0,read);
                            if(total.GetValueOrDefault()>0)
                            {
                                int percent=(int)(100*output.Position/total.Value);
                                if(percent>=last+10){progress(percent);last=percent;}
                            }
                        }
                        token.ThrowIfCancellationRequested();
                        if(total.HasValue && output.Position!=total.Value)throw new EndOfStreamException();
                    }
                }
            }
        }

        static void Extract(string archive,string destination,CancellationToken token)
        {
            string root=Path.GetFullPath(destination)+Path.DirectorySeparatorChar;
            using(var stream=File.OpenRead(archive))
            using(var zip=new ZipArchive(stream,ZipArchiveMode.Read))
                foreach(var entry in zip.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    var path=Path.GetFullPath(Path.Combine(root,entry.FullName));
                    if(!path.StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("评测组件路径无效。");
                    if(entry.Name.Length==0){Directory.CreateDirectory(path);continue;}
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using(var input=entry.Open())
                    using(var output=File.Create(path))input.CopyTo(output);
                }
        }
    }
}

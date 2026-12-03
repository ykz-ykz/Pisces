using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Pisces
{
    internal sealed class GitHubRelease
    {
        public string tag_name {get;set;}
        public string name {get;set;}
        public string published_at {get;set;}
        public string body {get;set;}
        public string body_html {get;set;}
        public bool draft {get;set;}
        public bool prerelease {get;set;}
        public ReleaseAsset[] assets {get;set;}
        internal Version Version {get{return GitHubUpdate.VersionOf(tag_name);}}
        internal string Page {get{return GitHubUpdate.Repository+"/releases/tag/"+Uri.EscapeDataString(tag_name);}}
        internal ReleaseAsset Asset {get{return (assets??new ReleaseAsset[0]).FirstOrDefault(a=>a!=null && a.name=="Pisces.exe" &&
            a.browser_download_url==GitHubUpdate.Repository+"/releases/download/"+tag_name+"/Pisces.exe" && a.size>0 && a.size<=128L*1024*1024 &&
            Regex.IsMatch(a.digest??"",@"\Asha256:[0-9a-fA-F]{64}\z"));}}
    }
    internal sealed class ReleaseAsset
    {
        public string name {get;set;}
        public string browser_download_url {get;set;}
        public string digest {get;set;}
        public long size {get;set;}
    }
    internal static class GitHubUpdate
    {
        internal const string Repository="https://github.com/ykz-ykz/Pisces";
        internal static readonly Version Current=VersionOf(typeof(GitHubUpdate).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>().InformationalVersion);
        static readonly HttpClient http=Client();
        static HttpClient Client()
        {
            var client=new HttpClient(new HttpClientHandler {UseCookies=false,AllowAutoRedirect=false}) {
                Timeout=TimeSpan.FromSeconds(20),MaxResponseContentBufferSize=2*1024*1024
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Pisces/"+Current);
            return client;
        }
        internal static Version VersionOf(string value)
        {
            Version version;
            return value!=null && Regex.IsMatch(value,@"\Av?(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)\z") &&
                Version.TryParse(value.TrimStart('v'),out version)?version:null;
        }
        internal static async Task<GitHubRelease> Latest(CancellationToken cancel)
        {
            using(var attempt=CancellationTokenSource.CreateLinkedTokenSource(cancel)){
                attempt.CancelAfter(TimeSpan.FromSeconds(4));
                try {
                    using(var response=await http.GetAsync(UpdateMirror.Root+"/latest.json",attempt.Token).ConfigureAwait(false)){
                        response.EnsureSuccessStatusCode();
                        var release=UpdateMirror.Read(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                        cancel.ThrowIfCancellationRequested();
                        return release;
                    }
                } catch(Exception e){
                    cancel.ThrowIfCancellationRequested();
                    if(!UpdateMirror.CanRetry(e))throw;
                }
            }
            return await GitHubLatest(cancel).ConfigureAwait(false);
        }
        static async Task<GitHubRelease> GitHubLatest(CancellationToken cancel)
        {
            using(var req=new HttpRequestMessage(HttpMethod.Get,"https://api.github.com/repos/ykz-ykz/Pisces/releases/latest")){
                req.Headers.Accept.ParseAdd("application/vnd.github.full+json");
                using(var response=await http.SendAsync(req,cancel).ConfigureAwait(false)){
                    if(response.StatusCode==HttpStatusCode.NotFound)return null;
                    response.EnsureSuccessStatusCode();
                    var release=new JavaScriptSerializer().Deserialize<GitHubRelease>(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                    if(release==null || release.Version==null)throw new InvalidDataException("无法识别发布版本。");
                    return release.draft || release.prerelease?null:release;
                }
            }
        }
        internal static async Task Download(ReleaseAsset asset,string path,IProgress<int> progress,CancellationToken cancel,bool mirror)
        {
            using(var attempt=CancellationTokenSource.CreateLinkedTokenSource(cancel)){
                if(mirror)attempt.CancelAfter(TimeSpan.FromSeconds(5));
                await DownloadFrom(asset,path,progress,attempt,mirror).ConfigureAwait(false);
            }
        }
        static async Task DownloadFrom(ReleaseAsset asset,string path,IProgress<int> progress,CancellationTokenSource attempt,bool mirror)
        {
            var cancel=attempt.Token;
            var uri=new Uri(mirror?UpdateMirror.Root+"/assets/"+asset.digest.Substring(7).ToLowerInvariant()+"/Pisces.exe":asset.browser_download_url);
            for(int redirects=0;redirects<5;redirects++){
                using(var response=await http.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,cancel).ConfigureAwait(false)){
                    if((int)response.StatusCode>=300 && (int)response.StatusCode<400){
                        var next=response.Headers.Location;
                        if(mirror || next==null)break;
                        uri=new Uri(uri,next);
                        if(uri.Scheme!="https" || !uri.IsDefaultPort || uri.UserInfo.Length!=0 ||
                            !(uri.Host=="github.com" || uri.Host.EndsWith(".githubusercontent.com",StringComparison.OrdinalIgnoreCase)))break;
                        continue;
                    }
                    response.EnsureSuccessStatusCode();
                    if(mirror)attempt.CancelAfter(TimeSpan.FromSeconds(12));
                    using(var input=await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using(cancel.Register(input.Dispose))
                    using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true)){
                        var buf=new byte[65536];int n,last=-1;long bytes=0;
                        try {
                            while((n=await input.ReadAsync(buf,0,buf.Length,cancel).ConfigureAwait(false))>0){
                                if(mirror)attempt.CancelAfter(TimeSpan.FromSeconds(12));
                                bytes+=n;if(bytes>asset.size)throw new InvalidDataException("安装包大小不匹配。");
                                await output.WriteAsync(buf,0,n,cancel).ConfigureAwait(false);
                                int percent=(int)(bytes*100/asset.size);
                                if(progress!=null && last!=percent){progress.Report(percent);last=percent;}
                            }
                        } catch(ObjectDisposedException) { cancel.ThrowIfCancellationRequested(); throw; }
                        catch(IOException) { cancel.ThrowIfCancellationRequested(); throw; }
                        if(bytes!=asset.size)throw new InvalidDataException("安装包下载不完整。");
                    }
                    return;
                }
            }
            throw new InvalidDataException("更新源未返回可用的安装包下载地址。");
        }
        static string IgnoreFile {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Pisces","ignored-update.txt");}}
        internal static bool Ignored(Version version)
        {
            try{return File.Exists(IgnoreFile) && File.ReadAllText(IgnoreFile).Trim()==version.ToString();}
            catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
        }
        internal static void Ignore(Version version)
        {
            string file=IgnoreFile,temp=file+"."+Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            try {File.WriteAllText(temp,version.ToString());if(File.Exists(file))File.Replace(temp,file,null);else File.Move(temp,file);}
            finally {if(File.Exists(temp))File.Delete(temp);}
        }
    }
}

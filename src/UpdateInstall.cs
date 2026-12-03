using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Pisces
{
    internal static class UpdateInstall
    {
        static string Signal(string id,string stage){return @"Local\Pisces.Update."+id+"."+stage;}
        static string Staged(string target,string id){return Path.Combine(Path.GetDirectoryName(target),".pisces-"+id+".update");}
        static void Clean(string path){try{File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}}
        static string Hash(string path)
        {
            using(var stream=File.OpenRead(path))using(var sha=SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
        }
        static void Verify(string path,string digest,Version version)
        {
            if(!String.Equals(Hash(path),digest,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("SHA-256 校验失败，请重新下载。");
            var info=FileVersionInfo.GetVersionInfo(path);
            if(info.ProductName!="Pisces" || new Version(info.FileMajorPart,info.FileMinorPart,info.FileBuildPart)!=version)
                throw new InvalidDataException("文件的产品或版本信息与发布说明不匹配。");
        }
        internal static async Task DownloadVerified(GitHubRelease release,string staged,IProgress<int> progress,CancellationToken cancel)
        {
            var asset=release.Asset;
            if(asset==null)throw new InvalidDataException("此版本缺少可校验的 Pisces.exe，可在 GitHub 查看发布详情。");
            string digest=asset.digest.Substring(7);
            try {
                await GitHubUpdate.Download(asset,staged,progress,cancel,true).ConfigureAwait(false);
                await Task.Run(()=>Verify(staged,digest,release.Version),cancel).ConfigureAwait(false);
                return;
            } catch(Exception e){
                cancel.ThrowIfCancellationRequested();
                if(!UpdateMirror.CanRetry(e))throw;
                File.Delete(staged);
            }
            if(progress!=null)progress.Report(0);
            await GitHubUpdate.Download(asset,staged,progress,cancel,false).ConfigureAwait(false);
            await Task.Run(()=>Verify(staged,digest,release.Version),cancel).ConfigureAwait(false);
        }
        internal static async Task Prepare(GitHubRelease release,IProgress<int> progress,CancellationToken cancel)
        {
            string id=Guid.NewGuid().ToString("N");
            using(var current=Process.GetCurrentProcess()){
                string target=current.MainModule.FileName, staged=Staged(target,id);
                bool handedOff=false;
                try {
                    await DownloadVerified(release,staged,progress,cancel).ConfigureAwait(false);
                    string digest=release.Asset.digest.Substring(7);
                    cancel.ThrowIfCancellationRequested();
                    string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Pisces","Updater");
                    Directory.CreateDirectory(folder);
                    foreach(var stale in Directory.EnumerateFiles(folder,"Pisces.Update*.exe"))Clean(stale);
                    string helper=Path.Combine(folder,"Pisces.Update."+id+".exe");
                    File.Copy(target,helper,true);
                    using(var ready=new EventWaitHandle(false,EventResetMode.ManualReset,Signal(id,"ready")))
                    using(var worker=Process.Start(new ProcessStartInfo(helper,"--apply-update "+current.Id+" "+
                        current.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture)+" "+id+" "+digest+" "+release.Version) {
                            UseShellExecute=false,WorkingDirectory=folder
                        })){
                        handedOff=await Task.Run(()=>ready.WaitOne(10000)).ConfigureAwait(false);
                        if(!handedOff)
                        {
                            try {if(!worker.HasExited)worker.Kill();}
                            catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
                            Clean(helper);
                            throw new IOException("更新助手未能就绪，当前版本仍可使用。");
                        }
                    }
                }finally{if(!handedOff)Clean(staged);}
            }
        }
        internal static void ConfirmStartup(string[] args)
        {
            if(args.Length!=2 || args[0]!="--updated")return;
            Guid id;if(!Guid.TryParseExact(args[1],"N",out id))return;
            try {using(var ok=EventWaitHandle.OpenExisting(Signal(id.ToString("N"),"started")))ok.Set();}
            catch(WaitHandleCannotBeOpenedException){}
        }
        static Process Launch(string target,string args)
        {
            return Process.Start(new ProcessStartInfo(target,args){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(target)});
        }
        internal static void Apply(string[] args)
        {
            int pid;long ticks;Guid key;
            if(args.Length!=6 || !Int32.TryParse(args[1],out pid) || !Int64.TryParse(args[2],out ticks) ||
                !Guid.TryParseExact(args[3],"N",out key) || args[4].Length!=64)return;
            var version=GitHubUpdate.VersionOf(args[5]);
            if(version==null || version<=GitHubUpdate.Current)return;
            string id=key.ToString("N"),target=null,staged=null,backup=null;
            bool stopped=false,replaced=false;
            try {
                using(var ready=EventWaitHandle.OpenExisting(Signal(id,"ready")))
                using(var parent=Process.GetProcessById(pid))
                using(var self=Process.GetCurrentProcess()){
                    if(parent.StartTime.ToUniversalTime().Ticks!=ticks || parent.SessionId!=self.SessionId)return;
                    target=parent.MainModule.FileName;
                    if(Hash(target)!=Hash(self.MainModule.FileName))return;
                    staged=Staged(target,id);backup=staged+".bak";
                    using(var guard=new FileStream(staged,FileMode.Open,FileAccess.Read,FileShare.Read))
                    {
                        Verify(staged,args[4],version);
                        ready.Set();
                        if(!parent.WaitForExit(45000))throw new IOException("原程序仍在运行。");
                        stopped=true;
                    }
                }
                using(var started=new EventWaitHandle(false,EventResetMode.ManualReset,Signal(id,"started"))){
                    File.Replace(staged,target,backup);replaced=true;
                    using(var next=Launch(target,"--updated "+id)){
                        for(int i=0;i<150;i++){
                            if(started.WaitOne(200)){Clean(backup);return;}
                            if(next.HasExited)break;
                        }
                        if(!next.HasExited){next.Kill();next.WaitForExit(5000);}
                    }
                    throw new IOException("新版未能正常启动。");
                }
            } catch(Exception){
                if(stopped){
                    try{if(replaced)File.Replace(backup,target,null);using(Launch(target,"")){}}
                    catch(Exception){MessageBox.Show("自动恢复失败。请从官方发布页重新下载 Pisces.exe。旧文件位置："+backup,"Pisces 更新");return;}
                    MessageBox.Show("更新未完成，已重新打开原版本。","Pisces 更新");
                }
            } finally {if(staged!=null)Clean(staged);}
        }
    }
}

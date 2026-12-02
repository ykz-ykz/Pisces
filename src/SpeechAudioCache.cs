using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Pisces
{
    internal sealed class SpeechAudioCache
    {
        internal const int MaxClip=1024*1024;
        const int Budget=16*1024*1024,MaxFiles=256;
        readonly string folder;
        public SpeechAudioCache(string folder) { this.folder=folder; }

        public string ClipPath(string host,string voice,string text,string model=BailianSpeech.Model,string ipa=null)
        {
            using(var sha=SHA256.Create())
            {
                string identity=String.Join("\n",new[]{host,model,voice,"pcm16-mono-"+PcmPlayback.SampleRate,text});
                if(ipa!=null)identity+="\nverified-ipa/1 "+ipa;
                var hash=sha.ComputeHash(Encoding.UTF8.GetBytes(identity));
                return Path.Combine(folder,BitConverter.ToString(hash).Replace("-","")+".pcm");
            }
        }
        public byte[] Read(string path)
        {
            try
            {
                var file=new FileInfo(path);
                if(!file.Exists)return null;
                if(file.Length<2 || file.Length>MaxClip || (file.Length&1)!=0){file.Delete();return null;}
                var bytes=File.ReadAllBytes(path);
                try {File.SetLastWriteTimeUtc(path,DateTime.UtcNow);}
                catch(IOException){}
                catch(UnauthorizedAccessException){}
                return bytes;
            }
            catch(IOException){return null;}
            catch(UnauthorizedAccessException){return null;}
        }
        public void Store(string path,MemoryStream bytes)
        {
            if(bytes.Length<2 || bytes.Length>MaxClip || (bytes.Length&1)!=0)return;
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                var dir=Directory.CreateDirectory(folder);
                using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    bytes.WriteTo(file);
                if(File.Exists(path))File.Replace(temp,path,null);
                else File.Move(temp,path);
                long size=0;
                int count=0;
                foreach(var file in dir.EnumerateFiles("*.pcm").OrderByDescending(f=>f.LastWriteTimeUtc))
                {
                    size+=file.Length;
                    if(++count>MaxFiles || size>Budget)
                    {
                        try {file.Delete();}
                        catch(IOException){}
                        catch(UnauthorizedAccessException){}
                    }
                }
            }
            catch(IOException){}
            catch(UnauthorizedAccessException){}
            finally
            {
                try{File.Delete(temp);}
                catch(IOException){}
                catch(UnauthorizedAccessException){}
            }
        }
    }
}

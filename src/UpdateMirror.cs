using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace Pisces
{
    internal static class UpdateMirror
    {
        internal const string Root="http://101.200.39.47/pisces";
        internal static string Asset(string hash,string fileName)
        {
            return Root+"/assets/"+hash.ToLowerInvariant()+"/"+Uri.EscapeDataString(fileName);
        }
        internal sealed class Envelope
        {
            public string payload {get;set;}
            public string signature {get;set;}
        }
        internal sealed class Manifest
        {
            public long checked_at {get;set;}
            public GitHubRelease release {get;set;}
        }
        internal static GitHubRelease Read(string json)
        {
            try {
                var parser=new JavaScriptSerializer();
                var envelope=parser.Deserialize<Envelope>(json);
                if(envelope==null || envelope.payload==null || envelope.signature==null)
                    throw new InvalidDataException("北京节点的版本清单不完整。");
                byte[] payload=Convert.FromBase64String(envelope.payload);
                byte[] signature=Convert.FromBase64String(envelope.signature);
                using(var key=typeof(UpdateMirror).Assembly.GetManifestResourceStream("Pisces.MirrorKey")){
                    if(key==null)throw new InvalidDataException("缺少北京节点的验签公钥。");
                    using(var reader=new StreamReader(key))
                    using(var rsa=RSA.Create()){
                        rsa.FromXmlString(reader.ReadToEnd());
                        if(!rsa.VerifyData(payload,signature,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))
                            throw new InvalidDataException("北京节点的版本清单签名无效。");
                    }
                }
                var manifest=parser.Deserialize<Manifest>(new UTF8Encoding(false,true).GetString(payload));
                long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if(manifest==null || manifest.checked_at<now-86400 || manifest.checked_at>now+600)
                    throw new InvalidDataException("北京节点的版本清单已过期。");
                var release=manifest.release;
                if(release==null || release.Version==null || release.draft || release.prerelease || release.Asset==null)
                    throw new InvalidDataException("北京节点的版本信息不完整。");
                return release;
            } catch(Exception e){
                if(!(e is ArgumentException || e is FormatException || e is InvalidOperationException ||
                     e is OverflowException || e is CryptographicException))throw;
                throw new InvalidDataException("北京节点的版本清单无法验证。",e);
            }
        }
        internal static bool CanRetry(Exception e)
        {
            return e is HttpRequestException || e is OperationCanceledException ||
                e is IOException || e is InvalidDataException || e is System.Net.WebException;
        }
    }
}

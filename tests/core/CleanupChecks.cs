using System;
using System.IO;
using System.Runtime.InteropServices;

namespace DriverScope
{
    internal static class CleanupChecks
    {
        static int passed;
        static void Check(bool state,string text)
        {
            if (!state) throw new Exception("Disk cleanup: "+text);
            ++passed;
        }

        const string GuidName="777cb194-860f-4716-8adc-75041bba7b77";
        const string Video=GuidName+"_VEN_1002&DEV_ABCD&SUBSYS_1234&REV_1.dxcache";

        // This entry point runs in the ordinary logic suite. Never call Run() on a real profile.
        internal static int Run()
        {
            passed=0;
            foreach(string valid in new[]{"test.TMP","thumbcache_256.db","архив.tmp",Video})
                Check(DiskCleanup.SafeName(valid),"valid component");
            foreach(string bad in new[]{null,"","..",".","file.tmp.","file.tmp ","file.tmp:stream", "a\\b.tmp",
                "a/b.tmp","C:a.tmp", "bad\u0000file.tmp","nul.tmp","PRN.tmp","con.tmp","aux.old.tmp","com3.tmp","LPT².tmp"})
                Check(!DiskCleanup.SafeName(bad),"invalid component");
            foreach(string folder in new[]{"0123456789abcdef","ABCDEF01","abc0153097a3a4"})
                Check(DiskCleanup.ShaderName(folder,true),"shader folder");
            foreach(string folder in new[]{null,"","..","Downloads","abcdef","abcdef01234567890","123456789\\A","1234567z"})
                Check(!DiskCleanup.ShaderName(folder,true),"invalid shader folder");
            foreach(string file in new[]{Video,GuidName+".dxcache",Video.ToUpperInvariant(),Video.Replace("1234","abcd1234")})
                Check(DiskCleanup.ShaderName(file,false),"shader file");
            foreach(string file in new[]{null,"","index.dxcache",GuidName+".bin",GuidName+".lock",GuidName+".val",
                GuidName+".idx",Video+".old",Video+"\n",Video.Replace("VEN","SUBSYS"),@"..\"+Video,Video+":data"})
                Check(!DiskCleanup.ShaderName(file,false),"non-cache file");
            const FileAttributes compressed=FileAttributes.Archive | FileAttributes.Compressed;
            Check(DiskCleanup.SafeAttributes(compressed,true) && !DiskCleanup.SafeAttributes(compressed,false),
                "compressed DirectX cache only");
            foreach(var attr in new[]{FileAttributes.Hidden,FileAttributes.ReadOnly,FileAttributes.Directory,
                FileAttributes.ReparsePoint,FileAttributes.System,FileAttributes.SparseFile,FileAttributes.Offline,
                FileAttributes.Encrypted,(FileAttributes)0x400000,(FileAttributes)0x40000,FileAttributes.Device})
                Check(!DiskCleanup.SafeAttributes(compressed|attr,true) && !DiskCleanup.SafeAttributes(attr,false),
                    "protected attributes "+attr);
            var shader=DiskCleanup.ShaderPreview();
            Check(shader.Count==0 && !shader.Available && !shader.Partial && shader.Description.Contains(".dxcache"),
                "no data loaded on preview");
            return passed;
        }

#if DRIV_CLEANUP_TEST
        // Dedicated executable. Both the writer and the production deletion path use this
        // same newly allocated synthetic profile. No actual user folders are opened.
        internal static readonly string Profile=Path.Combine(Path.GetTempPath(),"clean-"+Guid.NewGuid().ToString("N"));
        internal static Action<string> BeforeOpen;

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern bool CreateHardLinkW(string name,string existing,IntPtr security);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        [return:MarshalAs(UnmanagedType.U1)]
        static extern bool CreateSymbolicLinkW(string name,string target,int flags);

        static string Make(string folder,string name,int size,bool old=true)
        {
            string file=Path.Combine(folder,name);
            File.WriteAllBytes(file,new byte[size]);
            if(old)
            {
                var stamp=DateTime.UtcNow.AddDays(-17);
                File.SetCreationTimeUtc(file,stamp);
                File.SetLastWriteTimeUtc(file,stamp);
            }
            return file;
        }

        static void Fixtures()
        {
            if (Directory.Exists(Profile) || File.Exists(Profile) || Profile.StartsWith(@"\\") ||
                !Path.IsPathRooted(Profile) || Path.GetFullPath(Profile)!=Profile)
                throw new Exception("Unsafe synthetic profile");
            Console.WriteLine("Synthetic profile "+Profile);
            var nothing=DiskCleanup.Run(true,true,true);
            Check(nothing.Count==0 && nothing.Skipped==0 && !nothing.Partial,"missing folders");
            string local=Path.Combine(Profile,@"AppData\Local");
            string temp=Directory.CreateDirectory(Path.Combine(local,"Temp")).FullName;
            string thumbs=Directory.CreateDirectory(Path.Combine(local,@"Microsoft\Windows\Explorer")).FullName;
            string root=Directory.CreateDirectory(Path.Combine(local,"D3DSCache")).FullName;
            string shaders=Directory.CreateDirectory(Path.Combine(root,"abcdef0123456789")).FullName;
            string unknown=Directory.CreateDirectory(Path.Combine(root,"other")).FullName;
            string sub=Directory.CreateDirectory(Path.Combine(temp,"nested")).FullName;
            string outside=Directory.CreateDirectory(Path.Combine(Profile,"Downloads")).FullName;
            string linkTarget=Make(outside,"safe.tmp",391);
            string preservedShader=Make(outside,GuidName+".dxcache",151);
            Check(CreateHardLinkW(Path.Combine(temp,"linked.tmp"),linkTarget,IntPtr.Zero),"create hard link");
            bool fileLink=CreateSymbolicLinkW(Path.Combine(temp,"symbolic.tmp"),linkTarget,2);
            bool dirLink=CreateSymbolicLinkW(Path.Combine(root,"aabbccdd11223344"),outside,3);
            Console.WriteLine("Symbolic link support: file="+fileLink+" folder="+dirLink);

            string old=Make(temp,"Удалить.TMP",41);
            string empty=Make(temp,"empty.tmp",0);
            string fresh=Make(temp,"fresh.tmp",21,false);
            string created=Make(temp,"new-created.tmp",4);
            File.SetCreationTimeUtc(created,DateTime.UtcNow);
            string written=Make(temp,"new-written.tmp",5);
            File.SetLastWriteTimeUtc(written,DateTime.UtcNow);
            string hidden=Make(temp,"hidden.tmp",18);
            File.SetAttributes(hidden,FileAttributes.Hidden);
            string readOnly=Make(temp,"readonly.tmp",14);
            File.SetAttributes(readOnly,FileAttributes.ReadOnly);
            string other=Make(temp,"personal.txt",7);
            string nested=Make(sub,"nested.tmp",9);
            string busy=Make(temp,"busy.tmp",33);
            string changed=Make(temp,"changed.tmp",44);
            string replaced=Make(temp,"replaced.tmp",61);
            string db=Make(thumbs,"thumbcache_96.db",93,false);
            string extra=Make(thumbs,"other.db",95);
            string cache=Make(shaders,GuidName+".dxcache",801,false);
            string modified=Make(shaders,Video,805,false);
            string keep=Make(shaders,GuidName+".lock",5);
            string unrelated=Make(unknown,GuidName+".dxcache",4);
            Check(DiskCleanup.Run(false,false,false).Count==0 && File.Exists(old),"no selection");
            var preview=DiskCleanup.Shaders();
            Check(preview.Available && preview.Count==2 && preview.Bytes==1606 && File.Exists(cache),"shader count");
            BeforeOpen=path=>{
                if (path==@"\\?\"+changed)
                    File.AppendAllText(changed,"edited after enumeration");
                if (path==@"\\?\"+replaced)
                {
                    var c=File.GetCreationTimeUtc(replaced);
                    var w=File.GetLastWriteTimeUtc(replaced);
                    File.Move(replaced,Path.Combine(temp,"original.bak"));
                    Make(temp,"replaced.tmp",61);
                    File.SetCreationTimeUtc(replaced,c);
                    File.SetLastWriteTimeUtc(replaced,w);
                }
            };
            using(var guard=File.Open(busy,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            {
                var cleared=DiskCleanup.Run(true,false,false);
                Console.WriteLine("Temp: files="+cleared.Count+" bytes="+cleared.Bytes+" skipped="+cleared.Skipped);
                Check(cleared.Count==2 && cleared.Bytes==41 && cleared.Partial && cleared.Skipped>=6,"exact temp cleanup");
                Check(!File.Exists(old) && !File.Exists(empty),"deleted eligible files");
            }
            BeforeOpen=null;
            foreach(var file in new[]{fresh,created,written,hidden,readOnly,nested,other,busy,changed,replaced,
                Path.Combine(temp,"linked.tmp"),linkTarget,cache,db})
                Check(File.Exists(file),"protected temp scope "+Path.GetFileName(file));
            var explorer=DiskCleanup.Run(false,true,false);
            Check(explorer.Count==1 && explorer.Bytes==93 && !explorer.Partial && !File.Exists(db),"thumbnail removed");
            var directX=DiskCleanup.Run(false,false,true);
            Check(directX.Count==2 && directX.Bytes==1606 && !File.Exists(cache) && !File.Exists(modified),"shaders removed");
            foreach(var file in new[]{extra,keep,unrelated,preservedShader,busy,changed,replaced})
                Check(File.Exists(file),"other files preserved");
            Check(DiskCleanup.Run(false,true,true).Count==0,"repeat after cleaning");
            Check(Directory.Exists(shaders) && Directory.Exists(sub),"no directory removal");
            string target=Path.Combine(local,"FormerTemp");
            Directory.Move(temp,target);
            if(CreateSymbolicLinkW(temp,outside,3))
            {
                var redirected=DiskCleanup.Run(true,false,false);
                Check(redirected.Count==0 && redirected.Partial && File.Exists(linkTarget),"redirected root refused");
            }
            for(int i=0;i<550;i++)
            {
                int bytes=i%79;
                Make(thumbs,"iconcache_"+i+".db",bytes,false);
            }
            string last=Make(thumbs,"thumbcache_idx.db",37,false);
            var many=DiskCleanup.Run(false,true,false);
            Check(many.Count==1 && many.Bytes==37 && !File.Exists(last),"multiple enumeration buffers");
            Check(Directory.GetFiles(thumbs).Length==551,"nonmatching files untouched");
        }

        public static int Main()
        {
            try
            {
                Run();
                Fixtures();
                Console.WriteLine("Passed {0} checks, {1}-bit, isolated fixtures only.",passed,IntPtr.Size*8);
                return 0;
            }
            catch(Exception e) {Console.Error.WriteLine(e);return 1;}
        }
#endif
    }
}

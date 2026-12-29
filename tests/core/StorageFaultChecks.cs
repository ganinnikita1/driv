#if DRIV_STORAGE_TEST
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

namespace DriverScope
{
    // Compiled as a dedicated executable. Its BackupStore.Root is fixed at build time
    // to the unique test directory. Never call Save(), SetupAPI or a driver installer.
    internal static class StorageFaultChecks
    {
        static string root=Path.Combine(Path.GetTempPath(),"ds-"+Guid.NewGuid().ToString("N"));
        internal static string Sandbox {get {return root;}}
        static readonly string[] phases={"staging","copied","package","temporary","committed"};

        public static int Main(string[] args)
        {
            try
            {
                if (args.Length!=0)
                {
                    if (args.Length!=2 || !phases.Contains(args[0])) return 2;
                    root=Path.Combine(Path.GetTempPath(),"ds-"+Guid.ParseExact(args[1],"N").ToString("N"));
                }
                if (Directory.Exists(root) || File.Exists(root) || root.StartsWith(@"\\") ||
                    !Path.IsPathRooted(root) || Path.GetFullPath(root)!=root || BackupStore.Root!=root)
                    throw new InvalidOperationException("The generated storage directory is not available.");
                if (args.Length!=0) {BackupStore.InterruptWrite(args[0]);return 3;}
                Console.WriteLine("Isolated storage fixtures: "+root);
                BackupStore.TestStorage();
                return 0;
            }
            catch(Exception e) {Console.Error.WriteLine(e);return 1;}
        }

        internal static void TestInterruptions()
        {
            string original=root;
            try
            {
                foreach(string phase in phases)
                {
                    string key=Guid.NewGuid().ToString("N");
                    var start=new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,phase+" "+key)
                        {CreateNoWindow=true,UseShellExecute=false};
                    using(var child=Process.Start(start))
                        if(!child.WaitForExit(30000) || child.ExitCode!=73)
                            throw new Exception("Writer did not stop at "+phase);
                    root=Path.Combine(Path.GetTempPath(),"ds-"+key);
                    BackupStore.CheckRetry(phase);
                }
            }
            finally {root=original;}
        }
    }

    internal static partial class BackupStore
    {
        static int assertions;
        static readonly List<string> failures=new List<string>();
        static void Write(BackupRecord record) {Write(record,EncodeManifest(record));}
        static void Expect(bool value,string label)
        {
            Interlocked.Increment(ref assertions);
            if(!value) lock(failures) { if(failures.Count<16) failures.Add(label); }
        }
        static bool Refuses(Action action)
        {
            try {action();return false;}
            catch(InvalidDataException) {return true;}
            catch(IOException) {return true;}
            catch(UnauthorizedAccessException) {return true;}
            catch(XmlException) {return true;}
        }
        static BackupRecord Record(int i,string digest)
        {
            return new BackupRecord {
                Key=new Guid(i,0,0,new byte[8]).ToString("D"),
                DeviceId=@"LAB\DEMO\"+i,Name="Адаптер USB № "+i,Provider="Local test",
                Inf="oem"+i+".inf",OriginalInf="demo.inf",Digest=digest,
                Created=new DateTime(2026,1,1,12,0,0,DateTimeKind.Utc).AddMinutes(i),
                Version="1.2.3.4",Date="01.01.2026"
            };
        }

        static string Tree(string location,int kind)
        {
            EnsureDirectory(location);
            if (kind==1) return location; // empty
            if (kind==2) Directory.CreateDirectory(Path.Combine(location,"demo.inf"));
            else if (kind!=3) File.WriteAllText(Path.Combine(location,"demo.inf"),"[Test file]\r\n");
            string sub=Path.Combine(location,"Данные");
            Directory.CreateDirectory(sub);
            if (kind!=4)
                File.WriteAllBytes(Path.Combine(sub,kind==5?"renamed.txt":"part.txt"),
                    new byte[]{1,2,(byte)(kind==6?9:3),4});
            if (kind==7) File.WriteAllText(Path.Combine(location,"extra.txt"),"extra");
            return location;
        }

        static string stopAt;
        static partial void Checkpoint(string phase)
        {
            // End only the synthetic writer, without running cleanup in finally blocks.
            if (stopAt==phase) Environment.Exit(73);
        }

        internal static void InterruptWrite(string phase)
        {
            var old=Tree(Path.Combine(Root,"old"),6);
            Publish(old,Record(1,Fingerprint(old)));
            var source=Tree(Path.Combine(Root,"src"),0);
            stopAt=phase;
            Publish(source,Record(2,Fingerprint(source)));
        }

        internal static void CheckRetry(string phase)
        {
            string source=Path.Combine(Root,"src");
            string hash=Fingerprint(source);
            var original=Record(2,hash);
            bool committed=phase=="committed";
            bool copying=phase=="staging" || phase=="copied";
            var visible=ReadAll();
            Expect(visible.Count==(committed?2:1) && visible.Any(r=>r.Key==original.Key)==committed,"visibility "+phase);
            Expect(File.Exists(Verify(Read(Record(1,hash).Key))),"previous copy "+phase);
            Expect(Directory.Exists(original.Folder)!=copying,"package visibility "+phase);
            Expect(Directory.EnumerateDirectories(Packages,".stage-*").Any()==copying,"stage "+phase);
            Expect(File.Exists(ManifestPath(original.Key)+".tmp")==(phase=="temporary"),"temporary "+phase);
            var retry=Record(2,hash);
            retry.Key=Guid.NewGuid().ToString("D");
            var saved=Publish(source,retry);
            Expect(saved.Key==(committed?original.Key:retry.Key) && File.Exists(Verify(saved)),"retry "+phase);
            retry.Key=Guid.NewGuid().ToString("D");
            Expect(Publish(source,retry).Key==saved.Key && ReadAll().Count==2,"idempotence "+phase);
        }

        static void TestInvalidMetadata(BackupRecord valid)
        {
            var fresh=Tree(Path.Combine(Root,"fresh"),7);
            var huge=Record(400,Fingerprint(fresh));
            huge.Name=new string('&',15000);
            Expect(Refuses(()=>Publish(fresh,huge)) && !File.Exists(ManifestPath(huge.Key))
                && !Directory.Exists(huge.Folder),"oversized XML published");
            foreach(var attr in new []{"version","provider","name","date","nested","namespace"})
            {
                var doc=new XmlDocument {XmlResolver=null};
                doc.Load(ManifestPath(valid.Key));
                if (attr=="nested") doc.DocumentElement.AppendChild(doc.CreateElement("DriverScopeBackup"));
                else if (attr=="namespace") doc.LoadXml(doc.OuterXml.Replace("<DriverScopeBackup ","<DriverScopeBackup xmlns='urn:unknown' "));
                else doc.DocumentElement.RemoveAttribute(attr);
                using(var data=new MemoryStream())
                {
                    doc.Save(data);data.Position=0;
                    Expect(Refuses(()=>ReadManifest(data,valid.Key)),"malformed metadata "+attr);
                }
            }
            var blank=Record(402,valid.Digest);
            blank.Name=blank.Provider=blank.Version=blank.Date="";
            Write(blank);
            Expect(Same(blank,Read(blank.Key)),"optional values may be empty");
            var source=Tree(Path.Combine(Root,"empty-inf"),3);
            File.WriteAllBytes(Path.Combine(source,"demo.inf"),new byte[0]);
            var invalid=Record(401,Fingerprint(source));
            Expect(Refuses(()=>Publish(source,invalid)) && !File.Exists(ManifestPath(invalid.Key))
                && !Directory.Exists(invalid.Folder),"published empty INF");
            Tree(invalid.Folder,3);
            File.WriteAllBytes(Path.Combine(invalid.Folder,"demo.inf"),new byte[0]);
            Write(invalid);
            Expect(Refuses(()=>Verify(Read(invalid.Key))),"accepted backup with empty INF");
        }

        internal static void TestStorage()
        {
            Expect(!Directory.Exists(Root) && ReadAll().Count==0,"missing store");
            EnsureDirectory(Packages);
            string source=Tree(Path.Combine(Root,"sample"),0);
            string hash=Fingerprint(source);
            Expect(hash.Length==64 && Fingerprint(Tree(Path.Combine(Root,"same"),0))==hash,"stable tree");
            var good=Record(1,hash);
            CopyPackage(source,good);
            Write(good);
            good=Read(good.Key);
            var expected=Path.Combine(good.Folder,good.OriginalInf);
            Expect(Verify(good)==expected && File.Exists(expected),"copy and verify");
            Expect(!Directory.EnumerateDirectories(Packages,".stage-*").Any(),"published only after complete copy");

            for (int kind=1;kind<=7;kind++)
            {
                var fixture=Tree(Path.Combine(Root,"altered"+kind),kind);
                if (kind==1) Expect(Refuses(()=>Fingerprint(fixture)),"empty directory");
                else Expect(Fingerprint(fixture)!=hash,"file set change "+kind);
            }

            // An INF must be an actual file, even when the remaining files have a valid digest.
            var directory=Path.Combine(Root,"altered2");
            var wrongType=Record(2,Fingerprint(directory));
            Expect(Refuses(()=>Publish(directory,wrongType)) && !Directory.Exists(wrongType.Folder),"published directory as INF");
            Tree(wrongType.Folder,2);
            Write(wrongType);
            Expect(Refuses(()=>Verify(Read(wrongType.Key))),"directory named like an INF accepted");
            var gone=Record(3,new string('d',64));Write(gone);
            Expect(Refuses(()=>Verify(Read(gone.Key))),"missing package should not verify");
            using(var hold=new FileStream(expected,FileMode.Open,FileAccess.Read,FileShare.None))
                Expect(Refuses(()=>Verify(good)),"locked INF should not verify");
            Expect(Verify(good)==expected,"retry after lock");
            string extra=Path.Combine(good.Folder,"added.txt");
            File.WriteAllText(extra,"Synthetic unexpected file");
            Expect(Refuses(()=>Verify(good)),"unexpected payload");
            byte[] baseline=File.ReadAllBytes(ManifestPath(good.Key));
            var random=new Random(731);
            for (int i=0;i<32;i++)
            {
                var key=Record(20+i,hash).Key;
                byte[] original;
                using(var stream=new MemoryStream())
                {
                    WriteManifest(stream,Record(20+i,hash));
                    original=stream.ToArray();
                }
                File.WriteAllBytes(ManifestPath(key),original.Take(random.Next(1,original.Length-10)).ToArray());
                Expect(Refuses(()=>Read(key)),"partial manifest "+i);
            }
            File.WriteAllBytes(ManifestPath(good.Key)+".tmp",baseline);
            File.WriteAllBytes(ManifestPath(good.Key)+"x",baseline);
            File.WriteAllBytes(Path.Combine(Root,"invalid.xml"),baseline);
            Expect(ReadAll().Count==3,"ignore incomplete and non-XML filenames");

            // A second intact package for contention, stale selections and mixed files.
            var valid=Record(100,Fingerprint(Path.Combine(Root,"altered6")));
            CopyPackage(Path.Combine(Root,"altered6"),valid);
            Write(valid);valid=Read(valid.Key);
            var selected=Read(valid.Key);
            foreach (var mutate in new Action<BackupRecord>[] {
                x=>x.Name+="?",x=>x.Provider="different",x=>x.DeviceId="other",x=>x.Version="9.9.9.9",
                x=>x.Created=x.Created.AddTicks(1),x=>x.Inf="different.inf",x=>x.Date="02.01.2000",
                x=>x.OriginalInf="absent.inf",x=>x.Digest=new string('a',64)})
            {
                selected=Read(valid.Key);
                mutate(selected);
                Expect(Refuses(()=>Verify(selected)),"stale selection");
            }
            string locked=ManifestPath(valid.Key);
            using(var hold=new FileStream(locked,FileMode.Open,FileAccess.Read,FileShare.None))
                Expect(ReadAll().All(x=>x.Key!=valid.Key) && Refuses(()=>Verify(valid)),"manifest contention");
            Expect(Verify(valid)==Path.Combine(valid.Folder,valid.OriginalInf),"recovery after manifest unlock");

            Parallel.For(0,40,new ParallelOptions {MaxDegreeOfParallelism=4},i=>{
                var other=Record(200+i,valid.Digest);
                Write(other);
                Expect(Same(other,Read(other.Key)),"manifest commit "+i);
                Expect(Verify(Read(other.Key))==Path.Combine(valid.Folder,valid.OriginalInf),"shared package "+i);
            });
            var all=ReadAll();
            Expect(all.Count==44 && all.Select(x=>x.Key).Distinct().Count()==44,"manifest set");
            Expect(all.Select(x=>x.Created).SequenceEqual(all.Select(x=>x.Created).OrderByDescending(x=>x)),"newest first");
            Parallel.For(0,256,new ParallelOptions {MaxDegreeOfParallelism=6},i=>{
                var saved=Read(Record(200+i%40,valid.Digest).Key);
                Expect(File.Exists(Verify(saved)),"concurrent verification "+i);
            });
            Expect(!Directory.EnumerateFiles(Root,"*.tmp").Any(f=>f!=ManifestPath(good.Key)+".tmp"),"no partial commits");
            TestInvalidMetadata(valid);
            StorageFaultChecks.TestInterruptions();
            if(failures.Count>0) throw new Exception(String.Join(", ",failures));
            Console.WriteLine("Passed {0} filesystem checks. Synthetic data only.",assertions);
        }
    }
}
#endif

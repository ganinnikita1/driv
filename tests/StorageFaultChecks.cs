#if DRIV_STORAGE_TEST
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

namespace DriverScope
{
    // Compiled as a dedicated executable. Its BackupStore.Root is fixed at build time
    // to the unique test directory. Never call Save(), SetupAPI or a driver installer.
    internal static class StorageFaultChecks
    {
        static readonly string root=Path.Combine(Path.GetTempPath(),"ds-"+Guid.NewGuid().ToString("N"));
        internal static string Sandbox {get {return root;}}

        public static int Main()
        {
            try
            {
                if (Directory.Exists(root) || File.Exists(root) || root.StartsWith(@"\\") ||
                    !Path.IsPathRooted(root) || Path.GetFullPath(root)!=root || BackupStore.Root!=root)
                    throw new InvalidOperationException("The generated storage directory is not available.");
                Console.WriteLine("Isolated storage fixtures: "+root);
                BackupStore.TestStorage();
                return 0;
            }
            catch(Exception e) {Console.Error.WriteLine(e);return 1;}
        }
    }

    internal static partial class BackupStore
    {
        static int assertions;
        static readonly List<string> failures=new List<string>();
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
            CopyPackage(directory,wrongType);
            Directory.CreateDirectory(Path.Combine(wrongType.Folder,wrongType.OriginalInf));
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
            if(failures.Count>0) throw new Exception(String.Join(", ",failures));
            Console.WriteLine("Passed {0} filesystem checks. Synthetic data only.",assertions);
        }
    }
}
#endif

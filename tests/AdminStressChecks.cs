using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using System.Threading.Tasks;

namespace DriverScope
{
    // All inputs are synthetic. Do not query Windows, enumerate files or start installers here.
    internal sealed class AdminStressChecks
    {
        const int Seed=421093;
        int passed;
        readonly AppPackage[] apps=AppPackages.Catalog();

        void Check(bool success,string context,int item)
        {
            if (!success) throw new Exception("Admin stress failed: "+context+" #"+item+" seed "+Seed);
            Interlocked.Increment(ref passed);
        }

        void Detection()
        {
            var random=new Random(Seed);
            var products=new[]{"telegram","happ","deepseek"};
            var titles=new[]{"Telegram Desktop","Happ - Proxy Utility","DeepSeek Harness"};
            var publishers=new[]{"Telegram FZ-LLC","Happ","DeepSeek"};
            var arch=new[]{""," x86"," x64"," arm64"," (64-bit)"," (x86)"," (ARM64)"};
            var junk=new[]{" Proxy","4wizard"," helper"," x64 helper",".x updater"," --force"," (x65)","..3","/beta","\0patch"};
            for (int i=0;i<4096;i++)
            {
                int n=i%products.Length;
                var app=apps.Single(p=>p.Id==products[n]);
                string version=random.Next(100)+"."+random.Next(30)+"."+random.Next(200000);
                if (i%5==0) version+="-rc."+random.Next(100);
                string name=titles[n]+" "+version+arch[random.Next(arch.Length)];
                if ((i&1)==0) name=name.ToUpperInvariant();
                Check(AppPackages.Matches(app,"test"," "+name+"\t",publishers[n]),"installed version",i);
                Check(!AppPackages.Matches(app,"test",titles[n]+" "+version+junk[i%junk.Length],publishers[n]),"helper tool",i);
                Check(!AppPackages.Matches(app,"test",name,publishers[n]+" Tools"),"publisher mismatch",i);
            }
            var telegram=apps.Single(p=>p.Id=="telegram");
            var suffixes=new[]{"4wizard","7.5.4 Proxy","2.x updater","7.5.4 x64 helper","2 x86 x64",
                "7.5.4\nplugin","7.5.4 x64)","7.5.4 (x64","7.0-rc.2 helper",new string('1',65536)+"."};
            for (int i=0;i<suffixes.Length;i++)
                Check(!AppPackages.Matches(telegram,null,"Telegram Desktop "+suffixes[i],"Telegram FZ-LLC"),"invalid suffix",i);
            foreach (var app in apps)
                Check(!AppPackages.Matches(app,null,null,null),"empty registry entry",Array.IndexOf(apps,app));
        }

        void ExitCodes()
        {
            var other=new[]{0U,1U,1223U,3010U,0x800704C7U,0x80000000U,0x7FFFFFFFU,0xFFFFFFFFU};
            foreach (uint code in Enumerable.Range(0,512).Select(i=>0x8A150000U+(uint)i).Concat(other))
            foreach (bool registered in new[]{true,false})
            {
                var result=AppPackages.Interpret(unchecked((int)code),registered);
                bool already=code==0x8A150061 || code==0x8A15010D || (code==0x8A15002B && registered);
                bool reboot=code==3010 || code==0x8A150109 || code==0x8A15010B;
                bool success=already || reboot || (code==0 && registered);
                bool cancelled=code==1223 || code==0x800704C7 || code==0x8A150005 || code==0x8A15010C;
                bool diagnostic=success || cancelled || code==0 || code==0x8A15010A ||
                    result.Message.Contains("0x"+code.ToString("X8",CultureInfo.InvariantCulture));
                Check(diagnostic && result.Success==success && result.AlreadyInstalled==already &&
                    result.NeedsRestart==(reboot || code==0x8A15010A) && !result.TimedOut &&
                    !String.IsNullOrEmpty(result.Message),"WinGet registered="+registered,unchecked((int)code));
            }
            var timeout=AppInstallResult.Timeout();
            Check(timeout.TimedOut && !timeout.Success && !timeout.AlreadyInstalled && !timeout.NeedsRestart,"timeout",0);
        }

        static Exception[] AccessFailures()
        {
            return new Exception[]{new IOException("entry disappeared"),new UnauthorizedAccessException(),new SecurityException()};
        }

        void RegistryEnumeration()
        {
            int item=0;
            foreach (var error in AccessFailures())
            foreach (var app in apps)
            foreach (bool present in new[]{true,false})
            {
                int visited=0;
                bool found=AppPackages.AnyEntry(new[]{"other","blocked","target","last"},key=>{
                    ++visited;
                    if (key=="blocked") throw error;
                    if (!present || key!="target") return false;
                    switch (app.Id)
                    {
                        case "chrome": return AppPackages.Matches(app,key,"Google Chrome","Google LLC");
                        case "telegram": return AppPackages.Matches(app,key,"Telegram Desktop 7.5.4 x64","Telegram FZ-LLC");
                        case "happ": return AppPackages.Matches(app,key,"Happ - Proxy Utility","Happ");
                        case "deepseek": return AppPackages.Matches(app,key,"DeepSeek Harness 0.1.7-rc.1","DeepSeek");
                        default: return AppPackages.Matches(app,key,"ChatGPT","OpenAI");
                    }
                });
                bool expected=present && app.Id!="chatgpt";
                Check(found==expected && visited==(expected?3:4),"independent registry entries",item++);
            }
        }

        // Model the two AppModel calls using only the caller's private buffer.
        sealed class PackageFamily
        {
            public uint Size=1,Characters=2;
            public int Reads,Sizes,Changes,Error;
            public int Query(string family,ref uint count,IntPtr[] names,ref uint characters,IntPtr buffer)
            {
                if (family!="test") throw new Exception("Unexpected package family.");
                if (names==null)
                {
                    if (count!=0 || characters!=0 || buffer!=IntPtr.Zero) throw new Exception("Unexpected sizing call.");
                    ++Sizes;
                    count=Size;
                    characters=Characters;
                    return 122;
                }
                if (++Reads>3 || buffer==IntPtr.Zero || count!=Size || characters!=Characters || count!=names.Length)
                    throw new Exception("Invalid family buffer or retry count.");
                if (Reads<=Changes)
                {
                    count=++Size;
                    characters=Characters+=2;
                    return 122;
                }
                if (Error!=0) return Error;
                if (count>16 || characters<2*count) throw new Exception("Unexpected test buffer size.");
                for (int i=0;i<count;i++)
                {
                    names[i]=IntPtr.Add(buffer,4*i);
                    Marshal.WriteInt16(names[i],0,(short)('A'+i));
                    Marshal.WriteInt16(names[i],2,0);
                }
                return 0;
            }
        }

        void ChangingFamilies()
        {
            for (int changes=0;changes<=4;changes++)
            foreach (int error in new[]{0,5,1168})
            {
                var fake=new PackageFamily {Changes=changes,Error=error};
                var result=AppPackages.ReadFamily("test",fake.Query);
                int attempts=Math.Min(3,changes+1);
                string expected=error!=0 || changes>=3 ? "" : "ABC".Substring(0,attempts);
                Check(fake.Sizes==attempts && fake.Reads==attempts && String.Concat(result)==expected,
                    "AppModel changes and bounded retries "+error,changes);
            }
            foreach (var fake in new[]{new PackageFamily {Size=0},new PackageFamily {Size=1025},
                new PackageFamily {Characters=0},new PackageFamily {Characters=1048577}})
                Check(AppPackages.ReadFamily("test",fake.Query).Length==0 && fake.Sizes==1 && fake.Reads==0,
                    "reject invalid AppModel allocation",(int)fake.Characters);
        }

        void ProcessCompletion()
        {
            int item=0;
            foreach (bool exited in new[]{true,false})
            foreach (uint code in new[]{0U,0x8A15002BU,0x8A150061U,0x8A150011U,0x8A15010AU,3010U,1223U,0xFFFFFFFFU})
            for (int visible=1;visible<=5;visible++)
            {
                string trace="";
                var result=AppPackages.Finish(ms=>{
                    if (ms!=1200000) throw new Exception("Unexpected WinGet timeout.");
                    trace+="W";return exited;
                },()=>{trace+="E";return unchecked((int)code);},()=>{
                    trace+="R";return trace.Count(c=>c=='R')==visible;
                },ms=>{
                    if (ms!=500) throw new Exception("Unexpected registration delay.");
                    trace+="D";
                });
                bool poll=exited && (code==0 || code==0x8A15002B);
                bool success=exited && (code==3010 || code==0x8A150061 || (poll && visible<=4));
                string expected=exited?"WE":"W";
                if (poll) expected+="RDRDRDR".Substring(0,Math.Min(4,visible)*2-1);
                Check(trace==expected && result.TimedOut!=exited && result.Success==success &&
                    result.NeedsRestart==(exited && (code==3010 || code==0x8A15010A)) &&
                    result.AlreadyInstalled==(exited && (code==0x8A150061 || (code==0x8A15002B && visible<=4))),
                    "WinGet completion sequence",item++);
            }
        }

        void DirectoryPolicies()
        {
            var names=new[]{"thumbcache_16.db","thumbcache_96.db","THUMBCACHE_256.DB","thumbcache_wide_alternate.db",
                "thumbcache_custom_stream.db","thumbcache_idx.db"};
            var extra=new[]{"..\\","folder/","file:","\\","D:\\Temp\\","//share/"};
            for (int i=0;i<1024;i++)
            {
                var profile=@"C:\Users\Профиль "+i;
                var local=profile+@"\AppData\Local";
                var name=i%2==0 ? "файл "+i+".TMP" : names[(i/2)%names.Length];
                bool thumbnail=i%2!=0;
                Check(DiskReview.StandardProfile(profile,local) &&
                    !DiskReview.StandardProfile(profile,local+@"\Downloads") &&
                    !DiskReview.StandardProfile(profile+@"\..",profile+@"\..\AppData\Local"),"profile scope",i);
                Check(DiskReview.Candidate(name,thumbnail) && !DiskReview.Candidate(name,!thumbnail) &&
                    !DiskReview.Candidate(extra[i%extra.Length]+name,thumbnail) &&
                    !DiskReview.Candidate(name+".exe",thumbnail),"file scope",i);
            }
            for (int visits=11990;visits<=12010;visits++)
            for (int ms=1190;ms<=1210;ms++)
                Check(DiskReview.WithinBudget(visits,ms)==(visits<12000 && ms<1200),"scan budget",visits*10000+ms);
        }

        void FileAccounting()
        {
            var random=new Random(Seed+1);
            var cutoff=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);
            var extra=new[]{FileAttributes.ReparsePoint,FileAttributes.Offline,FileAttributes.Hidden,
                FileAttributes.Directory,FileAttributes.System,FileAttributes.Compressed,FileAttributes.SparseFile,
                FileAttributes.Encrypted,FileAttributes.Device};
            for (int batch=0;batch<96;batch++)
            {
                bool thumbnails=(batch&1)!=0;
                var result=new DiskCategory();
                decimal bytes=0;
                int count=0,skips=0;
                for (int row=0;row<512;row++)
                {
                    bool blocked=random.Next(4)==0;
                    var attrs=FileAttributes.Archive;
                    if (blocked) attrs|=extra[random.Next(extra.Length)] | extra[random.Next(extra.Length)];
                    int created=random.Next(-4,3),modified=random.Next(-4,3);
                    bool missing=random.Next(20)==0;
                    long size=random.Next(40)==0 ? -1 : (long)random.Next(100000)*65536;
                    if (row==487) { size=Int64.MaxValue; blocked=missing=false; attrs=FileAttributes.Normal; created=modified=-1; }
                    if (blocked || missing || size<0) ++skips;
                    else if (thumbnails || Math.Max(created,modified)<0)
                    {
                        if (bytes+size>Int64.MaxValue) ++skips;
                        else { bytes+=size; ++count; }
                    }
                    DiskReview.Consider(result,thumbnails,cutoff,attrs,missing ? DateTime.MinValue : cutoff.AddTicks(created),
                        cutoff.AddTicks(modified),size);
                    Check(result.Count==count && result.Bytes==bytes && result.Skipped==skips && result.Partial==(skips>0),
                        "metadata accounting",batch*512+row);
                }
            }
        }

        void RecycleBin()
        {
            var x86=typeof(DiskReview.RecycleInfo32);
            var x64=typeof(DiskReview.RecycleInfo);
            Check(Marshal.SizeOf(x86)==20 && Marshal.OffsetOf(x86,"Bytes").ToInt32()==4 &&
                Marshal.OffsetOf(x86,"Count").ToInt32()==12,"x86 recycle layout",0);
            Check(Marshal.SizeOf(x64)==24 && Marshal.OffsetOf(x64,"Bytes").ToInt32()==8 &&
                Marshal.OffsetOf(x64,"Count").ToInt32()==16,"x64 recycle layout",0);
            var values=new[]{Int64.MinValue,-1,0,1,Int32.MaxValue,4294967296L,Int64.MaxValue};
            int index=0;
            foreach (long bytes in values)
            foreach (long count in values)
            foreach (int status in new[]{Int32.MinValue,-1,0,1,Int32.MaxValue})
            {
                var bin=DiskReview.RecycleResult(status,new DiskReview.RecycleInfo {Bytes=bytes,Count=count});
                bool ok=status==0 && count>=0 && bytes>=0;
                Check(bin.Available==ok && bin.Partial!=ok && bin.Count==(ok ? count : 0) &&
                    bin.Bytes==(ok ? bytes : 0),"recycle totals",index++);
            }
        }

        void PartialResults()
        {
            // Complete, fault, cancel, pending and null in every position.
            for (int mask=0;mask<125;mask++)
            {
                var jobs=new TaskCompletionSource<DiskCategory>[3];
                var states=new[]{mask%5,mask/5%5,mask/25};
                for (int i=0;i<jobs.Length;i++)
                {
                    var job=jobs[i]=new TaskCompletionSource<DiskCategory>();
                    switch (states[i])
                    {
                        case 0: job.SetResult(new DiskCategory {Available=true,Count=i+1}); break;
                        case 1: job.SetException(new IOException("synthetic")); break;
                        case 2: job.SetCanceled(); break;
                        case 4: job.SetResult(null); break;
                    }
                }
                var results=DiskReview.Collect(jobs.Select(j=>j.Task).ToArray(),0);
                for (int i=0;i<jobs.Length;i++)
                {
                    if (states[i]==3) jobs[i].SetResult(new DiskCategory {Available=true,Count=999});
                    bool ok=states[i]==0;
                    Check(results[i].Available==ok && results[i].Partial!=ok && results[i].Count==(ok ? i+1 : 0),
                        "independent results",mask*3+i);
                }
            }
        }

        static System.Collections.Generic.IEnumerable<int> Entries(int size,Exception failure)
        {
            for (int i=0;i<size;i++) yield return i;
            if (failure!=null) throw failure;
        }

        void FolderFailures()
        {
            int item=0;
            foreach (int size in new[]{0,1,7,11999})
            foreach (var error in AccessFailures().Concat(new Exception[]{null}))
            {
                var result=new DiskCategory();
                using (var entries=Entries(size,error).GetEnumerator())
                {
                    while (DiskReview.Advance(entries,result))
                    {
                        ++result.Count;
                        result.Bytes+=200;
                    }
                }
                Check(result.Available==(size!=0 || error==null) && result.Partial==(error!=null) &&
                    result.Skipped==(error==null?0:1) && result.Count==size && result.Bytes==size*200,
                    "preserve partial folder results",item++);
            }
        }

        void StalledWorkers()
        {
            var pending=new Task<DiskCategory>[3];
            var jobs=new TaskCompletionSource<DiskCategory>[3];
            var starts=new int[3];
            Func<int,Task<DiskCategory>> start=i=>{
                ++starts[i];
                jobs[i]=new TaskCompletionSource<DiskCategory>();
                return jobs[i].Task;
            };
            var first=DiskReview.Schedule(pending,start);
            Parallel.For(0,256,new ParallelOptions {MaxDegreeOfParallelism=8},i=>{
                var again=DiskReview.Schedule(pending,start);
                Check(again!=pending && again.SequenceEqual(first) &&
                    DiskReview.Collect(again,0).All(r=>r.Partial && !r.Available),"bounded stuck workers",i);
                again[i%3]=null;
            });
            Check(starts.SequenceEqual(new[]{1,1,1}),"one worker per stalled category",0);
            jobs[0].SetException(new IOException("synthetic"));
            jobs[1].SetCanceled();
            DiskReview.Collect(first,0);
            var second=DiskReview.Schedule(pending,start);
            Check(starts.SequenceEqual(new[]{2,2,1}) && first[2]==second[2] && first[0]!=second[0] &&
                first[1]!=second[1],"replace only terminal workers",0);
            for (int i=0;i<jobs.Length;i++) jobs[i].SetResult(new DiskCategory {Available=true,Count=i+1});
            Check(DiskReview.Collect(second,0).Select(c=>c.Count).SequenceEqual(new long[]{1,2,3}),
                "all categories recover after timeout",0);
        }

        void ConcurrentReads()
        {
            var workers=Enumerable.Range(1,3).Select(i=>Task.FromResult(new DiskCategory {Available=true,Count=i})).ToArray();
            Parallel.For(0,2048,new ParallelOptions {MaxDegreeOfParallelism=8},i=>{
                var catalog=AppPackages.Catalog();
                int index=i%apps.Length;
                var app=catalog[index];
                var fake=new AppPackage(app.Id,app.Name,app.PackageId+" --force "+i,app.Source,app.Site,app.TermsUrl);
                catalog[index]=fake;
                bool rejected=false;
                try { AppPackages.InstallArguments(fake); }
                catch (ArgumentException) { rejected=true; }
                Check(rejected && AppPackages.Catalog()[index]==apps[index] &&
                    AppPackages.InstallArguments(app).Contains(" --id "+app.PackageId+" --exact --source "+app.Source+" "),
                    "catalog isolation",i);
                var result=DiskReview.Collect(workers,0);
                index=i%workers.Length;
                result[index].Count=-1;
                Check(workers[index].Result.Count==index+1 && DiskReview.Collect(workers,0)[index].Count==index+1,
                    "snapshot isolation",i);
            });
        }

        public static int Run()
        {
            var suite=new AdminStressChecks();
            suite.Detection();
            suite.ExitCodes();
            suite.RegistryEnumeration();
            suite.ChangingFamilies();
            suite.ProcessCompletion();
            suite.DirectoryPolicies();
            suite.FileAccounting();
            suite.RecycleBin();
            suite.PartialResults();
            suite.FolderFailures();
            suite.StalledWorkers();
            suite.ConcurrentReads();
            return suite.passed;
        }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace DriverScope
{
    // Pure policy checks. No shell calls, profile lookups or filesystem operations.
    internal static class DiskReviewChecks
    {
        static int passed;
        static void Check(bool success,string title)
        {
            if (!success) throw new Exception("FAIL: "+title);
            ++passed;
        }

        public static int Run()
        {
            passed=0;
            var preview=DiskReview.Preview();
            Check(preview.Length==3 && preview.All(c=>!c.Available && !c.Partial && c.Count==0 && c.Bytes==0 &&
                !String.IsNullOrEmpty(c.Title) && !String.IsNullOrEmpty(c.Description)),"preview has no measured data");
            preview[0].Bytes=5;
            Check(DiskReview.Preview()[0].Bytes==0,"preview produces fresh categories");

            const string profile=@"C:\Users\Example";
            const string local=profile+@"\AppData\Local";
            Check(DiskReview.StandardProfile(profile,local),"standard user profile");
            Check(!DiskReview.StandardProfile(profile,profile+@"\Downloads"),"exclude redirected local data");
            Check(!DiskReview.StandardProfile(@"\\server\share",@"\\server\share\AppData\Local"),"exclude network profile");
            Check(!DiskReview.StandardProfile(@"C:\Users\..\Windows",@"C:\Users\..\Windows\AppData\Local"),"no path traversal");
            Check(!DiskReview.StandardProfile("",""),"missing profile");
            const FileAttributes dir=FileAttributes.Directory;
            Check(DiskReview.RegularDirectory(dir | FileAttributes.Hidden),"AppData itself may be hidden");
            Check(!DiskReview.RegularDirectory(dir | FileAttributes.ReparsePoint),"skip junctions");
            Check(!DiskReview.RegularDirectory(dir | FileAttributes.Offline),"skip offline parents");
            Check(!DiskReview.RegularDirectory(FileAttributes.Normal),"ordinary file is not a directory");

            Check(DiskReview.Candidate("x.TMP",false),"temporary files");
            foreach (var name in new[]{"report.docx","app.log","x.tmp.exe","x.tmp ",@"sub\x.tmp","../x.tmp","a:b.tmp",".tmp"})
                Check(!DiskReview.Candidate(name,false),"ignore "+name);
            Check(DiskReview.Candidate("thumbcache_256.db",true) && DiskReview.Candidate("THUMBCACHE_idx.DB",true),"thumbnail caches");
            foreach (var name in new[]{"iconcache_256.db","thumbcache_.db","thumbcache_report.db","thumbcache_256.db.bak","x.tmp"})
                Check(!DiskReview.Candidate(name,true),"exclude other Explorer files "+name);

            var cutoff=new DateTime(2026,1,16,12,0,0,DateTimeKind.Utc);
            var old=cutoff.AddTicks(-1);
            var newer=cutoff.AddDays(1);
            var result=new DiskCategory();
            const FileAttributes normal=FileAttributes.Archive;
            DiskReview.Consider(result,false,cutoff,normal,old,old,8192);
            Check(result.Count==1 && result.Bytes==8192 && !result.Partial,"old temp file contributes logical size");
            DiskReview.Consider(result,false,cutoff,normal,old,cutoff,800);
            DiskReview.Consider(result,false,cutoff,normal,newer,old,800);
            DiskReview.Consider(result,false,cutoff,normal,old,newer,800);
            Check(result.Count==1 && result.Bytes==8192 && !result.Partial,"strictly older for both timestamps");
            DiskReview.Consider(result,true,cutoff,normal,newer,newer,1024);
            Check(result.Count==2 && result.Bytes==9216,"cache size is independent of temp age");
            foreach (var attr in new[]{FileAttributes.Directory,FileAttributes.ReparsePoint,FileAttributes.Hidden,
                FileAttributes.System,FileAttributes.Offline,FileAttributes.SparseFile,FileAttributes.Encrypted,
                FileAttributes.Compressed,FileAttributes.Device})
            {
                long before=result.Skipped;
                DiskReview.Consider(result,false,cutoff,normal | attr,old,old,1000);
                Check(result.Count==2 && result.Bytes==9216 && result.Partial && result.Skipped==before+1,
                    "exclude and report "+attr);
            }
            DiskReview.Consider(result,false,cutoff,normal,DateTime.MinValue,old,4);
            DiskReview.Consider(result,false,cutoff,normal,old,old,-1);
            DiskReview.Consider(result,false,cutoff,normal,old,old,Int64.MaxValue);
            Check(result.Bytes==9216 && result.Count==2 && result.Skipped==12,"missing timestamp, invalid size, overflow");
            foreach (bool thumbnail in new[]{false,true})
            {
                var estimate=new DiskCategory();
                foreach (var flag in new[]{FileAttributes.ReadOnly,(FileAttributes)0x40000,(FileAttributes)0x400000})
                {
                    long before=estimate.Skipped;
                    DiskReview.Consider(estimate,thumbnail,cutoff,normal|flag,old,old,8192);
                    Check(estimate.Bytes==0 && estimate.Count==0 && estimate.Partial && estimate.Skipped==before+1,
                        "omit protected files from "+(thumbnail?"thumbnail":"temp")+" estimate "+flag);
                }
                DiskReview.Consider(estimate,thumbnail,cutoff,normal|FileAttributes.NotContentIndexed,old,old,1024);
                Check(estimate.Bytes==1024 && estimate.Count==1 && estimate.Skipped==3,"eligible file after exclusions");
            }
            Check(DiskReview.WithinBudget(0,0) && !DiskReview.WithinBudget(12000,0) &&
                !DiskReview.WithinBudget(0,1200),"independent visit and time budgets");

            Check(Marshal.SizeOf(typeof(DiskReview.RecycleInfo32))==20 &&
                Marshal.OffsetOf(typeof(DiskReview.RecycleInfo32),"Count").ToInt32()==12,"SHQUERYRBINFO x86");
            Check(Marshal.SizeOf(typeof(DiskReview.RecycleInfo))==24 &&
                Marshal.OffsetOf(typeof(DiskReview.RecycleInfo),"Count").ToInt32()==16,"SHQUERYRBINFO x64");
            var bin=new DiskReview.RecycleInfo { Size=24, Count=12, Bytes=5000000000L };
            var ok=DiskReview.RecycleResult(0,bin);
            Check(ok.Available && !ok.Partial && ok.Count==12 && ok.Bytes==bin.Bytes,"64-bit recycle size");
            var failed=DiskReview.RecycleResult(-1,bin);
            Check(!failed.Available && failed.Partial && failed.Bytes==0,"failed recycle query");
            bin.Count=-1;
            Check(!DiskReview.RecycleResult(0,bin).Available,"invalid count");
            Check(DiskReview.RecycleResult(0,new DiskReview.RecycleInfo()).Available,"empty bin is a valid result");
            int calls=0;
            Func<string,int> clear=path=>{++calls;return 0;};
            foreach(var bad in new[]{null,"","C:","C:/",@"C:\Users",@"\\server\share",@"1:\",@"*:\",@"C:\\",@"C:\."})
                Check(DiskReview.EmptyChecked(bad,_=>ok,clear).Contains("пропущена") && calls==0,"never clear an invalid drive");
            var empty=new DiskCategory{Available=true};
            Check(DiskReview.EmptyChecked(@"C:\",_=>empty,clear).Contains("уже пуста") && calls==0,"empty bin");
            Check(DiskReview.EmptyChecked(@"C:\",_=>failed,clear).Contains("недоступна") && calls==0,"inaccessible bin");
            Check(DiskReview.EmptyChecked(@"C:\",_=>ok,_=>-1).Contains("не смогла"),"shell failure");
            Check(DiskReview.EmptyChecked(@"C:\",_=>ok,clear).Contains("остались") && calls==1,"check residual files");
            Check(DiskReview.EmptyChecked(@"D:\",p=>calls==1?ok:empty,p=>{++calls;return p==@"D:\"?0:-1;})=="Корзина очищена." && calls==2,"exact one-drive cleanup");
            return passed;
        }
    }
}

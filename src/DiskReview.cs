using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading.Tasks;

namespace DriverScope
{
    internal sealed class DiskCategory
    {
        public string Title, Description;
        public long Bytes, Count, Skipped;
        public bool Available, Partial;

        internal void Skip() { ++Skipped; Partial=true; }
        internal DiskCategory Snapshot() { return (DiskCategory)MemberwiseClone(); }
    }

    internal static class DiskReview
    {
        const int VisitLimit=12000, FolderMilliseconds=1200, ScanMilliseconds=2200;
        const FileAttributes Excluded=FileAttributes.ReparsePoint | FileAttributes.System |
            FileAttributes.Hidden | FileAttributes.Offline | FileAttributes.SparseFile |
            FileAttributes.Compressed | FileAttributes.Encrypted | FileAttributes.Device;
        static readonly char[] Separators={'\\','/',':'};
        static readonly string[] ThumbnailNames={
            "16","32","48","96","256","768","1280","1920","2560","idx","exif","sr","wide",
            "wide_alternate","custom_stream"
        };

        // shellapi.h switches to one-byte packing only outside _WIN64.
        // Keep both layouts explicit since the executable is AnyCPU.
        [StructLayout(LayoutKind.Sequential, Pack=1)]
        internal struct RecycleInfo32
        {
            public uint Size;
            public long Bytes, Count;
        }

        [StructLayout(LayoutKind.Sequential, Pack=8)]
        internal struct RecycleInfo
        {
            public uint Size;
            public long Bytes, Count;
        }

        [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int SHQueryRecycleBinW(string root,ref RecycleInfo info);

        [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int SHQueryRecycleBinW(string root,ref RecycleInfo32 info);

        [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int SHEmptyRecycleBinW(IntPtr window,string root,uint flags);

        static DiskCategory Category(int index)
        {
            if (index==3) return DiskCleanup.ShaderPreview();
            if (index==0) return new DiskCategory {
                Title="Временные файлы",
                Description="Файлы .tmp старше 14 дней в папке Temp вашего профиля, без подпапок."
            };
            if (index==1) return new DiskCategory {
                Title="Кэш миниатюр",
                Description="Миниатюры Проводника. Windows создаст их заново по мере необходимости."
            };
            return new DiskCategory {
                Title="Корзина",
                Description="Ваша корзина на диске Windows. Проверьте содержимое перед очисткой."
            };
        }

        public static DiskCategory[] Preview()
        {
            return new[]{Category(0),Category(1),Category(2)};
        }

        static DiskCategory Unavailable(int index,string reason)
        {
            var result=Category(index);
            result.Partial=true;
            result.Description=reason;
            return result;
        }

        internal static DiskCategory RecycleResult(int status,RecycleInfo info)
        {
            if (status!=0 || info.Count<0 || info.Bytes<0)
                return Unavailable(2,"Windows не сообщила размер корзины.");
            var result=Category(2);
            result.Available=true;
            result.Bytes=info.Bytes;
            result.Count=info.Count;
            return result;
        }

        static DiskCategory Recycle(string root)
        {
            // Passing an empty root would silently include other drives.
            if (!DriveRoot(root))
                return Unavailable(2,"Не удалось определить диск Windows.");
            if (!Environment.Is64BitProcess)
            {
                var packed=new RecycleInfo32 { Size=(uint)Marshal.SizeOf(typeof(RecycleInfo32)) };
                int code=SHQueryRecycleBinW(root,ref packed);
                return RecycleResult(code,new RecycleInfo {Bytes=packed.Bytes,Count=packed.Count});
            }
            var info=new RecycleInfo { Size=(uint)Marshal.SizeOf(typeof(RecycleInfo)) };
            int status=SHQueryRecycleBinW(root,ref info);
            return RecycleResult(status,info);
        }

        static bool DriveRoot(string path)
        {
            return path!=null && path.Length==3 && path[1]==':' && path[2]=='\\' &&
                ((path[0]>='A' && path[0]<='Z') || (path[0]>='a' && path[0]<='z'));
        }

        // Called only after the separate, default-No confirmation in SetupCenter.
        internal static string EmptyBin()
        {
            using (var user=System.Security.Principal.WindowsIdentity.GetCurrent())
                if (new System.Security.Principal.WindowsPrincipal(user).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
                    throw new UnauthorizedAccessException("Откройте driv без прав администратора.");
            const uint noConfirmation=1, noProgress=2, noSound=4;
            return EmptyChecked(Path.GetPathRoot(Environment.SystemDirectory),Recycle,
                drive=>SHEmptyRecycleBinW(IntPtr.Zero,drive,noConfirmation|noProgress|noSound));
        }

        internal static string EmptyChecked(string root,Func<string,DiskCategory> query,Func<string,int> empty)
        {
            if (!DriveRoot(root)) return "Не удалось определить диск Windows. Корзина пропущена.";
            var before=query(root);
            if (!before.Available || before.Partial) return "Корзина недоступна.";
            if (before.Count==0 && before.Bytes==0) return "Корзина уже пуста.";
            if (empty(root)!=0) return "Windows не смогла очистить корзину полностью.";
            var after=query(root);
            if (!after.Available || after.Partial) return "Не удалось проверить результат очистки корзины.";
            return after.Count==0 && after.Bytes==0 ? "Корзина очищена." : "В корзине остались файлы.";
        }

        // Neither the TEMP variable nor a caller-supplied path can select the scan root.
        internal static bool StandardProfile(string profile,string local)
        {
            if (String.IsNullOrEmpty(profile) || profile.Length<=3 || profile[1]!=':' || profile[2]!='\\' ||
                !Char.IsLetter(profile[0]) || profile.IndexOf('/')>=0 || profile.IndexOf(':',2)>=0) return false;
            foreach (var part in profile.Substring(3).Split('\\'))
                if (part.Length==0 || part.EndsWith(".") || part.EndsWith(" ")) return false;
            return String.Equals(local,profile+@"\AppData\Local",StringComparison.OrdinalIgnoreCase);
        }

        internal static bool RegularDirectory(FileAttributes attributes)
        {
            return (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint |
                FileAttributes.Offline))==FileAttributes.Directory;
        }

        static bool LocalFolder(string path)
        {
            var root=Path.GetPathRoot(path);
            if (new DriveInfo(root).DriveType!=DriveType.Fixed) return false;
            // Check each parent before touching its children. AppData itself is normally hidden.
            var current=root;
            foreach (string part in path.Substring(root.Length).Split('\\'))
            {
                current=Path.Combine(current,part);
                if (!RegularDirectory(File.GetAttributes(current))) return false;
            }
            return true;
        }

        internal static bool Candidate(string name,bool thumbnail)
        {
            if (String.IsNullOrEmpty(name) || name.IndexOfAny(Separators)>=0) return false;
            if (!thumbnail) return name.Length>4 && name.EndsWith(".tmp",StringComparison.OrdinalIgnoreCase);
            if (!name.StartsWith("thumbcache_",StringComparison.OrdinalIgnoreCase) ||
                !name.EndsWith(".db",StringComparison.OrdinalIgnoreCase)) return false;
            var suffix=name.Substring("thumbcache_".Length,name.Length-"thumbcache_.db".Length);
            foreach (var known in ThumbnailNames)
                if (String.Equals(known,suffix,StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        internal static void Consider(DiskCategory result,bool thumbnail,DateTime cutoff,FileAttributes attributes,
            DateTime created,DateTime modified,long bytes)
        {
            if ((attributes & (Excluded | FileAttributes.Directory))!=0 || bytes<0 ||
                created.Year<=1601 || modified.Year<=1601)
            {
                result.Skip();
                return;
            }
            if (!thumbnail && (created>=cutoff || modified>=cutoff)) return;
            if (bytes>Int64.MaxValue-result.Bytes) { result.Skip(); return; }
            result.Bytes+=bytes;
            ++result.Count;
        }

        internal static bool WithinBudget(int visited,long milliseconds)
        {
            return visited<VisitLimit && milliseconds<FolderMilliseconds;
        }

        internal static bool Advance(System.Collections.IEnumerator entries,DiskCategory result)
        {
            try
            {
                bool more=entries.MoveNext();
                result.Available=true;
                return more;
            }
            catch (IOException) { result.Skip(); }
            catch (UnauthorizedAccessException) { result.Skip(); }
            catch (SecurityException) { result.Skip(); }
            return false;
        }

        static DiskCategory Folder(int index)
        {
            var timer=Stopwatch.StartNew();
            bool thumbnail=index==1;
            var profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile,Environment.SpecialFolderOption.DoNotVerify);
            var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,Environment.SpecialFolderOption.DoNotVerify);
            if (!StandardProfile(profile,local)) return Unavailable(index,"Нестандартное расположение профиля. Проверка пропущена.");
            string path=Path.Combine(local,thumbnail ? @"Microsoft\Windows\Explorer" : "Temp");
            if (!LocalFolder(path)) return Unavailable(index,"Проверка перенаправленной или недоступной папки пропущена.");

            var result=Category(index);
            var cutoff=DateTime.UtcNow.AddDays(-14);
            int visited=0;
            // One level only. Enumeration supplies file metadata without opening the files.
            using (var entries=new DirectoryInfo(path).EnumerateFileSystemInfos().GetEnumerator())
            {
                while (WithinBudget(visited,timer.ElapsedMilliseconds))
                {
                    if (!Advance(entries,result)) break;
                    ++visited;
                    var file=entries.Current as FileInfo;
                    if (file==null || !Candidate(file.Name,thumbnail)) continue;
                    try
                    {
                        var attributes=file.Attributes;
                        if ((attributes & Excluded)!=0) { result.Skip(); continue; }
                        Consider(result,thumbnail,cutoff,attributes,file.CreationTimeUtc,file.LastWriteTimeUtc,file.Length);
                    }
                    catch (IOException) { result.Skip(); }
                    catch (UnauthorizedAccessException) { result.Skip(); }
                    catch (SecurityException) { result.Skip(); }
                }
            }
            if (!WithinBudget(visited,timer.ElapsedMilliseconds))
            {
                result.Partial=true;
                result.Description+=" Достигнут лимит проверки.";
            }
            if (result.Skipped>0) result.Description+=" Пропущено объектов — "+result.Skipped+".";
            return result;
        }

        // Bound the caller's wait even if a Windows API stalls. Never accumulate blocked
        // workers when the user requests another review while the prior call is pending.
        static readonly Task<DiskCategory>[] Pending=new Task<DiskCategory>[4];
        static DiskCategory Read(int index)
        {
            try
            {
                if (index==3) return DiskCleanup.Shaders();
                return index==2 ? Recycle(Path.GetPathRoot(Environment.SystemDirectory)) : Folder(index);
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException ||
                      ex is ArgumentException || ex is NotSupportedException || ex is EntryPointNotFoundException ||
                      ex is DllNotFoundException)) throw;
                return Unavailable(index,"Windows не предоставила доступ к данным этой категории.");
            }
        }

        public static DiskCategory[] Scan()
        {
            return Collect(Schedule(Pending,index=>Task.Run(()=>Read(index))),ScanMilliseconds);
        }

        internal static Task<DiskCategory>[] Schedule(Task<DiskCategory>[] pending,Func<int,Task<DiskCategory>> start)
        {
            lock (pending)
            {
                for (int i=0;i<pending.Length;i++)
                    if (pending[i]==null || pending[i].IsCompleted)
                        pending[i]=start(i);
                return (Task<DiskCategory>[])pending.Clone();
            }
        }

        internal static DiskCategory[] Collect(Task<DiskCategory>[] tasks,int milliseconds)
        {
            // Concurrent reviews share workers. Keep failures and mutable results local.
            try { Task.WaitAll(tasks,milliseconds); }
            catch (AggregateException) { /* Report each failed category below. */ }
            var results=new DiskCategory[tasks.Length];
            for (int i=0;i<tasks.Length;i++)
            {
                var task=tasks[i];
                if (!task.IsCompleted)
                    results[i]=Unavailable(i,"Windows не ответила за отведённое время. Повторите проверку позже.");
                else if (task.IsCanceled || task.Exception!=null || task.Result==null)
                    results[i]=Unavailable(i,"Не удалось проверить эту категорию. Повторите проверку позже.");
                else results[i]=task.Result.Snapshot();
            }
            return results;
        }
    }
}

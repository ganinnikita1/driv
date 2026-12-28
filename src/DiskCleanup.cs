using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace DriverScope
{
    internal sealed class DiskCleanResult
    {
        public long Count,Bytes,Skipped;
        public bool Partial;
    }

    internal static class DiskCleanup
    {
        enum Kind { Temp, Thumbs, Shaders }
        const uint ListDirectory=1, ReadAttributes=0x80, DeleteAccess=0x10000;
        const uint OpenExisting=3, BackupSemantics=0x02000000, OpenReparsePoint=0x00200000;
        const int FileIdBothDirectoryInfo=10, FileDispositionInfo=4, NoMoreFiles=18;
        // Don't recall files from remote storage, even if they look local.
        const FileAttributes Recall=(FileAttributes)(0x40000 | 0x400000);

        [StructLayout(LayoutKind.Sequential, Pack=4)]
        struct HandleInfo
        {
            public FileAttributes Attributes;
            public long Created,Accessed,Written;
            public uint Volume,LengthHigh,LengthLow,Links,IdHigh,IdLow;
            public long Size {get {return ((long)LengthHigh<<32)|LengthLow;}}
            public long Id {get {return ((long)IdHigh<<32)|IdLow;}}
        }

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        static extern SafeFileHandle CreateFileW(string path,uint access,FileShare share,IntPtr security,
            uint disposition,uint flags,IntPtr template);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle h,StringBuilder name,int length,uint flags);
        [DllImport("kernel32.dll")]
        static extern bool GetFileInformationByHandle(SafeFileHandle h,out HandleInfo info);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle h,int what,[Out] byte[] buffer,int length);
        [DllImport("kernel32.dll")]
        static extern bool SetFileInformationByHandle(SafeFileHandle h,int what,ref byte delete,int length);

        public static DiskCategory ShaderPreview()
        {
            return new DiskCategory {Title="Кэш шейдеров DirectX",
                Description="Файлы .dxcache в D3DSCache. При следующем запуске игр возможна повторная компиляция шейдеров."};
        }

        public static DiskCategory Shaders()
        {
            return Inspect(Kind.Shaders,false);
        }

        public static DiskCleanResult Run(bool temp,bool thumbs,bool shaders)
        {
            var result=new DiskCleanResult();
            if (!temp && !thumbs && !shaders) return result;
#if !DRIV_CLEANUP_TEST
            using (var user=WindowsIdentity.GetCurrent())
                if (!user.IsAuthenticated || user.IsSystem || new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new UnauthorizedAccessException("Для очистки запустите driv без прав администратора.");
#endif
            foreach (var kind in new[]{Kind.Temp,Kind.Thumbs,Kind.Shaders})
            {
                if (kind==Kind.Temp ? !temp : kind==Kind.Thumbs ? !thumbs : !shaders) continue;
                var part=Inspect(kind,true);
                result.Bytes+=part.Bytes;
                result.Count+=part.Count;
                result.Skipped+=part.Skipped;
                result.Partial|=part.Partial || !part.Available;
            }
            return result;
        }

        internal static bool ShaderName(string name,bool directory)
        {
            if (String.IsNullOrEmpty(name) || name.Length>100) return false;
            const string id=@"[0-9A-F]{8}-(?:[0-9A-F]{4}-){3}[0-9A-F]{12}";
            const string gpu=@"(?:_VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4}&SUBSYS_[0-9A-F]{4,8}&REV_[0-9A-F]{1,2})?";
            return Regex.IsMatch(name,directory ? @"\A[0-9A-F]{8,16}\z" : @"\A"+id+gpu+@"\.dxcache\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        internal static bool SafeName(string name)
        {
            return !String.IsNullOrEmpty(name) && name.Length<=255 && name.IndexOfAny(Path.GetInvalidFileNameChars())<0 &&
                !name.EndsWith(".",StringComparison.Ordinal) && !name.EndsWith(" ",StringComparison.Ordinal) &&
                !Regex.IsMatch(name,@"\A(?:con|nul|prn|aux|(?:com|lpt)[0-9¹²³])\s*\.",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        internal static bool SafeAttributes(FileAttributes attributes,bool shader)
        {
            const FileAttributes allowed=FileAttributes.Normal|FileAttributes.Archive|
                FileAttributes.Temporary|FileAttributes.NotContentIndexed;
            // DirectX creates compressed caches on NTFS. Report logical lengths,
            // which can exceed physical space reclaimed. Temp and Explorer retain
            // their existing uncompressed-only review policy.
            var flags=shader ? allowed|FileAttributes.Compressed : allowed;
            return (attributes & ~flags)==0;
        }

        static bool ExactPath(SafeFileHandle h,string path)
        {
            var name=new StringBuilder(path.Length+2);
            uint n=GetFinalPathNameByHandleW(h,name,name.Capacity,0);
            return n==path.Length && String.Equals(name.ToString(),path,StringComparison.OrdinalIgnoreCase);
        }

        // Hold each parent without FILE_SHARE_DELETE until all its children finish.
        // OPEN_REPARSE_POINT opens a link itself, so no redirected directory is followed.
        static SafeFileHandle Pin(string path,bool enumerate,out HandleInfo info)
        {
            info=new HandleInfo();
            var h=CreateFileW(path,ReadAttributes | (enumerate ? ListDirectory : 0),FileShare.ReadWrite,
                IntPtr.Zero,OpenExisting,BackupSemantics | OpenReparsePoint,IntPtr.Zero);
            if (h.IsInvalid)
            {
                int code=Marshal.GetLastWin32Error();
                h.Dispose();
                if (code==2 || code==3) return null;
                throw new IOException();
            }
            if (GetFileInformationByHandle(h,out info) && DiskReview.RegularDirectory(info.Attributes) &&
                (info.Attributes & Recall)==0 && ExactPath(h,path)) return h;
            h.Dispose();
            throw new IOException();
        }

        static bool Expected(Exception e)
        {
            return e is IOException || e is InvalidDataException || e is UnauthorizedAccessException || e is SecurityException ||
                e is ArgumentException || e is NotSupportedException || e is EntryPointNotFoundException;
        }

        static DiskCategory Inspect(Kind kind,bool remove)
        {
            var result=kind==Kind.Shaders ? ShaderPreview() : new DiskCategory();
            var handles=new List<SafeFileHandle>();
            try
            {
#if DRIV_CLEANUP_TEST
                string profile=CleanupChecks.Profile;
                string local=profile+@"\AppData\Local";
#else
                string profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile,Environment.SpecialFolderOption.DoNotVerify);
                string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,Environment.SpecialFolderOption.DoNotVerify);
#endif
                if (!DiskReview.StandardProfile(profile,local) || Path.GetFullPath(profile)!=profile)
                    throw new IOException();
                var drive=new DriveInfo(Path.GetPathRoot(local));
                // FILE_ID_BOTH_DIR_INFO and BY_HANDLE_FILE_INFORMATION share an NTFS 64-bit file ID.
                if (drive.DriveType!=DriveType.Fixed || drive.DriveFormat!="NTFS") throw new IOException();
                string path=@"\\?\"+drive.Name;
                string suffix=kind==Kind.Temp ? "Temp" : kind==Kind.Thumbs ? @"Microsoft\Windows\Explorer" : "D3DSCache";
                var parts=(local.Substring(drive.Name.Length)+"\\"+suffix).Split('\\');
                HandleInfo info=new HandleInfo();
                for(int i=0;i<parts.Length;i++)
                {
                    path+=(i==0?"":"\\")+parts[i];
                    var h=Pin(path,i==parts.Length-1,out info);
                    if (h==null) {result.Available=true;return result;}
                    handles.Add(h);
                }
                result.Available=true;
                var visit=new Visit(kind,remove,result);
                visit.Read(path,handles[handles.Count-1],info.Volume,kind==Kind.Shaders);
            }
            catch(Exception e)
            {
                if (!Expected(e)) throw;
                result.Skip();
            }
            finally
            {
                for(int i=handles.Count-1;i>=0;i--) handles[i].Dispose();
            }
            return result;
        }

        // Enumerate by the pinned directory handle, not a second path lookup.
        // Each record includes identity as well as size and dates for revalidation.
        sealed class Visit
        {
            readonly Kind kind;
            readonly bool remove;
            readonly DiskCategory result;
            readonly Stopwatch timer=Stopwatch.StartNew();
            readonly long cutoff=DateTime.UtcNow.AddDays(-14).ToFileTimeUtc();
            int visited;
            public Visit(Kind kind,bool remove,DiskCategory result)
            {
                this.kind=kind;this.remove=remove;this.result=result;
            }

            public void Read(string path,SafeFileHandle folder,uint volume,bool shaderRoot)
            {
                var buffer=new byte[16384];
                while (GetFileInformationByHandleEx(folder,FileIdBothDirectoryInfo,buffer,buffer.Length))
                {
                    // FILE_ID_BOTH_DIR_INFO.Name begins at byte 104 on both x86 and x64.
                    for(int offset=0;;)
                    {
                        if (!DiskReview.WithinBudget(visited++,timer.ElapsedMilliseconds))
                        {
                            result.Partial=true;
                            return;
                        }
                        if (offset>buffer.Length-104) throw new InvalidDataException();
                        int next=BitConverter.ToInt32(buffer,offset);
                        int bytes=BitConverter.ToInt32(buffer,offset+60);
                        if (bytes<=0 || bytes>510 || (bytes&1)!=0 || bytes>buffer.Length-offset-104 ||
                            (next!=0 && (next<104+bytes || next>buffer.Length-offset))) throw new InvalidDataException();
                        var name=Encoding.Unicode.GetString(buffer,offset+104,bytes);
                        var attr=(FileAttributes)BitConverter.ToUInt32(buffer,offset+56);
                        if (shaderRoot)
                        {
                            if (ShaderName(name,true) && (attr & FileAttributes.Directory)!=0)
                                Subfolder(path+"\\"+name,volume,BitConverter.ToInt64(buffer,offset+96));
                        }
                        else if ((kind==Kind.Shaders ? ShaderName(name,false) : DiskReview.Candidate(name,kind==Kind.Thumbs))
                            && SafeName(name))
                        {
                            File(path+"\\"+name,volume,BitConverter.ToInt64(buffer,offset+96),attr,
                                BitConverter.ToInt64(buffer,offset+8),BitConverter.ToInt64(buffer,offset+24),
                                BitConverter.ToInt64(buffer,offset+40));
                        }
                        if (next==0) break;
                        offset+=next;
                    }
                }
                if (Marshal.GetLastWin32Error()!=NoMoreFiles) throw new IOException();
            }

            void Subfolder(string path,uint volume,long id)
            {
                try
                {
                    HandleInfo info;
                    using (var child=Pin(path,true,out info))
                    {
                        if (child==null || info.Volume!=volume || info.Id!=id) {result.Skip();return;}
                        Read(path,child,volume,false);
                    }
                }
                catch(Exception e)
                {
                    if (!Expected(e)) throw;
                    result.Skip();
                }
            }

            void File(string path,uint volume,long id,FileAttributes attr,long created,long written,long size)
            {
                const long firstYear=365L*TimeSpan.TicksPerDay; // FILETIME begins on 1601-01-01.
                if (!SafeAttributes(attr,kind==Kind.Shaders) || size<0 || created<firstYear || written<firstYear || id==0 ||
                    size>long.MaxValue-result.Bytes) {result.Skip();return;}
                if (kind==Kind.Temp && (created>=cutoff || written>=cutoff)) return;
                if (remove)
                {
#if DRIV_CLEANUP_TEST
                    if (CleanupChecks.BeforeOpen!=null) CleanupChecks.BeforeOpen(path);
#endif
                    using (var h=CreateFileW(path,ReadAttributes|DeleteAccess,FileShare.None,IntPtr.Zero,
                        OpenExisting,OpenReparsePoint,IntPtr.Zero))
                    {
                        HandleInfo info;
                        byte disposition=1;
                        if (h.IsInvalid || !GetFileInformationByHandle(h,out info) || info.Volume!=volume ||
                            info.Id!=id || info.Links!=1 || info.Attributes!=attr || info.Size!=size ||
                            info.Created!=created || info.Written!=written || !ExactPath(h,path) ||
                            !SetFileInformationByHandle(h,FileDispositionInfo,ref disposition,1))
                        {
                            result.Skip();
                            return;
                        }
                    }
                }
                result.Bytes+=size;
                ++result.Count;
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace DriverScope
{
    // Transport and Authenticode only. Never invoke the downloaded executable.
    internal static class PackageDownload
    {
        const long Limit = 6L * 1024 * 1024 * 1024;
        const int RedirectLimit = 5;
        static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
        static readonly Dictionary<string,string[]> Hosts = new Dictionary<string,string[]>(IgnoreCase) {
            { "AMD", new[] { "drivers.amd.com" } },
            { "NVIDIA", new[] { "us.download.nvidia.com", "international.download.nvidia.com", "download.nvidia.com" } },
            { "Intel", new[] { "downloadmirror.intel.com" } },
            { "Lenovo", new[] { "download.lenovo.com" } },
            { "HP", new[] { "ftp.hp.com" } },
            { "Dell", new[] { "downloads.dell.com" } }
        };
        // Exact subject organization values, never substrings or a certificate's
        // friendly/display name. A new legal publisher must be reviewed first.
        static readonly Dictionary<string,string[]> Publishers = new Dictionary<string,string[]>(IgnoreCase) {
            { "AMD", new[] { "Advanced Micro Devices", "Advanced Micro Devices Inc.", "Advanced Micro Devices, Inc." } },
            { "NVIDIA", new[] { "NVIDIA Corporation" } },
            { "Intel", new[] { "Intel Corporation" } },
            { "Lenovo", new[] { "Lenovo (United States) Inc.", "Lenovo, (United States) Inc.", "Lenovo (Beijing) Limited", "Lenovo Group Limited" } },
            { "HP", new[] { "HP Inc.", "Hewlett-Packard Company" } },
            { "Dell", new[] { "Dell Inc.", "Dell Technologies Inc." } }
        };

        static bool Https(string value, out Uri uri)
        {
            uri = null;
            return !String.IsNullOrEmpty(value) && value.Length <= 8192 &&
                value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                !value.Any(c => c <= 32 || c >= 127 || c == '\\' || c == '#') &&
                Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.IsWellFormedOriginalString() &&
                uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.HostNameType == UriHostNameType.Dns &&
                uri.UserInfo.Length == 0 && value.IndexOf('@', 8, value.IndexOf('/', 8) >= 0 ? value.IndexOf('/', 8) - 8 : value.Length - 8) < 0;
        }

        public static bool Allowed(string brand, string url)
        {
            string[] hosts;
            Uri uri;
            return brand != null && Hosts.TryGetValue(brand, out hosts) && Https(url, out uri) &&
                hosts.Contains(uri.IdnHost, IgnoreCase) && uri.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                !Regex.IsMatch(uri.AbsolutePath, "%(?:00|2f|5c|25)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        static void ValidateHash(string hash)
        {
            if (!String.IsNullOrEmpty(hash) && !Regex.IsMatch(hash, @"\A[0-9a-fA-F]{64}\z"))
                throw new InvalidDataException("Производитель указал некорректную контрольную сумму SHA-256.");
        }

        static string LocalExe(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path) || path.Length < 7 ||
                path[1] != ':' || path[2] != '\\' || path.IndexOf(':', 2) != -1 ||
                !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                !IgnoreCase.Equals(Path.GetFullPath(path), path))
                throw new InvalidDataException("Нужен полный путь к локальному файлу EXE.");
            for (var dir = Directory.GetParent(path); dir != null; dir = dir.Parent)
                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Ссылки на каталоги в пути к пакету запрещены.");
            return path;
        }

        public static string Fetch(string brand, string url, string sha256, string destination,
            Action<long,long> progress, CancellationToken cancel, string referer = null)
        {
            cancel.ThrowIfCancellationRequested();
            ValidateHash(sha256);
            if (!Allowed(brand, url)) throw new InvalidDataException("Адрес пакета не входит в список официальных источников.");
            string output = LocalExe(destination);
            if (File.Exists(output)) throw new IOException("Файл назначения уже существует.");
            string temp = Path.Combine(Path.GetDirectoryName(output), Guid.NewGuid().ToString("N") + ".part.exe");
            bool created = false;
            using (var budget = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                budget.CancelAfter(TimeSpan.FromMinutes(90));
                try
                {
                    using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, FileOptions.SequentialScan))
                    {
                        created = true;
                        Transfer(brand, url, referer, file, progress, budget.Token);
                        file.Flush(true);
                    }
                    budget.Token.ThrowIfCancellationRequested();
                    string signer = Verify(brand, temp, sha256);
                    budget.Token.ThrowIfCancellationRequested();
                    File.Move(temp, output); // Same volume, never overwrite another file.
                    created = false;
                    return signer;
                }
                catch (Exception ex)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (budget.IsCancellationRequested)
                        throw new IOException("Истекло время загрузки пакета. Повторите попытку.", ex);
                    var web = ex as WebException;
                    if (web != null)
                    {
                        using (var response = web.Response as HttpWebResponse)
                        {
                            string code = response == null ? "" : " (HTTP " + (int)response.StatusCode + ")";
                            throw new IOException("Не удалось скачать пакет с сайта производителя" + code + ". Проверьте подключение и повторите поиск.", ex);
                        }
                    }
                    throw;
                }
                finally
                {
                    if (created)
                    {
                        try { File.Delete(temp); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
            }
        }

        static void Transfer(string brand, string address, string referer, FileStream file,
            Action<long,long> progress, CancellationToken cancel)
        {
            for (int step = 0; ; ++step)
            {
                cancel.ThrowIfCancellationRequested();
                if (!Allowed(brand, address))
                    throw new InvalidDataException("Загрузка прервана. Сайт перенаправил запрос за пределы разрешённых адресов.");
                var request = (HttpWebRequest)WebRequest.Create(address);
                request.UserAgent = BuildInfo.UserAgent;
                request.AllowAutoRedirect = false;
                request.Timeout = request.ReadWriteTimeout = 60000;
                request.AutomaticDecompression = DecompressionMethods.None;
                if (IgnoreCase.Equals(brand, "AMD"))
                {
                    Uri source;
                    request.Referer = Https(referer, out source) && IgnoreCase.Equals(source.IdnHost, "www.amd.com")
                        ? source.AbsoluteUri : "https://www.amd.com/";
                }
                using (cancel.Register(request.Abort))
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    int status = (int)response.StatusCode;
                    string redirect = RedirectAddress(brand, request.RequestUri, status,
                        response.Headers[HttpResponseHeader.Location], step);
                    if (redirect != null) { address = redirect; continue; }
                    long expected = response.ContentLength;
                    ValidateResponse(status, response.ContentEncoding, expected,
                        () => new DriveInfo(Path.GetPathRoot(file.Name)).AvailableFreeSpace);
                    using (var input = response.GetResponseStream())
                        CopyBody(input, file, expected, progress, cancel);
                    return;
                }
            }
        }

        internal static string RedirectAddress(string brand, Uri current, int status, string location, int step)
        {
            if (status != 301 && status != 302 && status != 303 && status != 307 && status != 308) return null;
            if (step >= RedirectLimit) throw new InvalidDataException("Слишком много перенаправлений при загрузке.");
            Uri next;
            if (String.IsNullOrWhiteSpace(location) || location.Length > 8192 ||
                !Uri.TryCreate(current, location, out next))
                throw new InvalidDataException("Получен некорректный адрес перенаправления.");
            if (!next.IsAbsoluteUri || !String.Equals(next.AbsolutePath,current.AbsolutePath,StringComparison.Ordinal))
                throw new InvalidDataException("Сервер изменил путь к установщику. Загрузка остановлена.");
            if (!Allowed(brand, next.AbsoluteUri))
                throw new InvalidDataException("Загрузка прервана. Сайт перенаправил запрос за пределы разрешённых адресов.");
            return next.AbsoluteUri;
        }

        static void ValidateLength(long expected)
        {
            if (expected != -1 && (expected < 2 || expected > Limit))
                throw new InvalidDataException("Размер пакета некорректен или превышает ограничение 6 ГиБ.");
        }

        internal static void ValidateResponse(int status, string encoding, long expected, Func<long> freeSpace)
        {
            if (status != 200 || (!String.IsNullOrEmpty(encoding) && !IgnoreCase.Equals(encoding, "identity")))
                throw new InvalidDataException("Сервер не предоставил полный установочный файл.");
            ValidateLength(expected);
            if (expected > 0 && freeSpace() < expected)
                throw new IOException("Недостаточно места для загрузки. Размер пакета — " + ((expected+1048575)/1048576) + " МБ.");
        }

        internal static void CopyBody(Stream input, Stream file, long expected, Action<long,long> progress,
            CancellationToken cancel, Func<long> elapsedMilliseconds = null)
        {
            cancel.ThrowIfCancellationRequested();
            ValidateLength(expected);
            byte[] buffer = new byte[131072];
            long received = 0, reported = 0, lastReport = 0;
            var timer = Stopwatch.StartNew();
            if (progress != null) progress(0, expected);
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                int n = input.Read(buffer, 0, buffer.Length);
                cancel.ThrowIfCancellationRequested();
                if (n == 0) break;
                if (received + n > Limit || (expected >= 0 && received + n > expected))
                    throw new InvalidDataException("Превышен допустимый размер загрузки.");
                if ((received == 0 && buffer[0] != 'M') || (received < 2 && received + n >= 2 && buffer[1 - received] != 'Z'))
                    throw new InvalidDataException("Сервер вернул другой документ вместо пакета Windows.");
                file.Write(buffer, 0, n);
                received += n;
                cancel.ThrowIfCancellationRequested();
                // A full last block is not EOF. Wait for the next read before reporting 100%.
                if (progress == null || received < 2 || received == expected) continue;
                long now = elapsedMilliseconds == null ? timer.ElapsedMilliseconds : elapsedMilliseconds();
                if (now - lastReport < 150) continue;
                progress(received, expected);
                lastReport = now;
                reported = received;
            }
            if (received < 2 || (expected > 0 && received != expected))
                throw new InvalidDataException("Загрузка прервалась до получения полного пакета.");
            if (progress != null && received != reported) progress(received, expected);
            cancel.ThrowIfCancellationRequested();
        }

        static bool Executable(FileStream file)
        {
            if (file.Length < 128 || file.Length > Limit) return false;
            using (var reader = new BinaryReader(file, Encoding.ASCII, true))
            {
                if (reader.ReadUInt16() != 0x5A4D) return false;
                file.Position = 60;
                int pe = reader.ReadInt32();
                if (pe < 64 || pe > file.Length - 96) return false;
                file.Position = pe;
                if (reader.ReadUInt32() != 0x4550) return false;
                file.Position = pe + 20L;
                ushort optional = reader.ReadUInt16(), flags = reader.ReadUInt16(), magic = reader.ReadUInt16();
                file.Position = pe + 24L + 68;
                ushort subsystem = reader.ReadUInt16();
                return optional >= 70 && pe + 24L + optional <= file.Length && (flags & 0x2002) == 2 &&
                       (magic == 0x10b || magic == 0x20b) && (subsystem == 2 || subsystem == 3);
            }
        }

        public static string Verify(string brand, string path, string sha256)
        {
            string[] names;
            if (brand == null || !Publishers.TryGetValue(brand, out names))
                throw new InvalidDataException("Неизвестный издатель пакета.");
            ValidateHash(sha256);
            path = LocalExe(path);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Ссылка вместо установочного файла запрещена.");
            // Hold the same read handle without sharing for writing/deletion
            // across PE inspection, optional digest comparison and WinVerifyTrust.
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (!Executable(file)) throw new InvalidDataException("Файл не является установщиком Windows EXE.");
                if (!String.IsNullOrEmpty(sha256))
                {
                    file.Position = 0;
                    using (var hash = SHA256.Create())
                        if (!IgnoreCase.Equals(BitConverter.ToString(hash.ComputeHash(file)).Replace("-", ""), sha256))
                            throw new InvalidDataException("Контрольная сумма SHA-256 не совпадает с опубликованной производителем.");
                }
                file.Position = 0;
                string org = TrustedOrganization(file);
                if (!names.Contains(org, IgnoreCase))
                    throw new InvalidDataException("Издатель подписи «" + org + "» не соответствует производителю " + brand + ".");
                return org;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct FileInfoNative
        {
            public uint Size;
            public IntPtr Path, Handle, Subject;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct TrustData
        {
            public uint Size;
            public IntPtr Policy, Client;
            public uint UI, Revocation, Choice;
            public IntPtr File;
            public uint Action;
            public IntPtr State, Url;
            public uint Flags, Context;
            public IntPtr Settings;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ProviderCertHeader { public uint Size; public IntPtr Context; }

        [DllImport("wintrust.dll", ExactSpelling=true)]
        static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
        [DllImport("wintrust.dll", ExactSpelling=true)]
        static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
        [DllImport("wintrust.dll", ExactSpelling=true)]
        static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr data, uint index, int counterSigner, uint counterIndex);
        [DllImport("wintrust.dll", ExactSpelling=true)]
        static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer, uint index);
        [DllImport("crypt32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
        static extern uint CertGetNameStringW(IntPtr cert, uint type, uint flags,
            [MarshalAs(UnmanagedType.LPStr)] string oid, StringBuilder name, uint size);

        static string TrustedOrganization(FileStream file)
        {
            Guid policy = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE"); // GENERIC_VERIFY_V2
            var info = new FileInfoNative { Size = (uint)Marshal.SizeOf(typeof(FileInfoNative)), Handle = file.SafeFileHandle.DangerousGetHandle() };
            var data = new TrustData {
                Size = (uint)Marshal.SizeOf(typeof(TrustData)), UI = 2, Revocation = 1, Choice = 1, Action = 1,
                Flags = 0x80 | 0x2000 | 0x4000, // Chain revocation excluding root, disable MD2/4, apply Internet-zone policy.
                Context = 1
            };
            try
            {
                info.Path = Marshal.StringToHGlobalUni(file.Name);
                data.File = Marshal.AllocHGlobal((int)info.Size);
                Marshal.StructureToPtr(info, data.File, false);
                int result = WinVerifyTrust(new IntPtr(-1), ref policy, ref data);
                if (result != 0)
                    throw new InvalidDataException("Windows не подтвердила подпись пакета или статус отзыва сертификата (0x" +
                        result.ToString("X8", CultureInfo.InvariantCulture) + "). Установка заблокирована.");
                // Use the leaf of the signer Windows actually verified, not the
                // first certificate embedded in a potentially multi-signed file.
                IntPtr provider = data.State == IntPtr.Zero ? IntPtr.Zero : WTHelperProvDataFromStateData(data.State);
                IntPtr signer = provider == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvSignerFromChain(provider, 0, 0, 0);
                IntPtr entry = signer == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvCertFromChain(signer, 0);
                if (entry == IntPtr.Zero) throw new InvalidDataException("Не найден проверенный сертификат издателя.");
                var leaf = (ProviderCertHeader)Marshal.PtrToStructure(entry, typeof(ProviderCertHeader));
                var text = new StringBuilder(512);
                uint length = leaf.Context == IntPtr.Zero ? 0 : CertGetNameStringW(leaf.Context, 3, 0, "2.5.4.10", text, 512);
                if (length <= 1 || length >= 512 || length != text.Length + 1)
                    throw new InvalidDataException("В сертификате не указана организация издателя.");
                return text.ToString();
            }
            finally
            {
                if (data.State != IntPtr.Zero) { data.Action = 2; WinVerifyTrust(new IntPtr(-1), ref policy, ref data); }
                if (data.File != IntPtr.Zero) Marshal.FreeHGlobal(data.File);
                if (info.Path != IntPtr.Zero) Marshal.FreeHGlobal(info.Path);
                GC.KeepAlive(file);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;

namespace DriverScope
{
    internal sealed class BackupRecord
    {
        public string Key { get; internal set; }
        public string Name { get; internal set; }
        public string DeviceId { get; internal set; }
        public string Version { get; internal set; }
        public string Provider { get; internal set; }
        public string Date { get; internal set; }
        public string Inf { get; internal set; }
        public string OriginalInf { get; internal set; }
        public string Digest { get; internal set; }
        public DateTime Created { get; internal set; }
        public string Folder { get { return Path.Combine(BackupStore.Root, "Packages", Digest); } }
    }

    // One small device manifest per snapshot. Multiple devices can use the same
    // immutable DriverStore package. All paths are derived locally, never read
    // from a user-controlled manifest as absolute or relative directory paths.
    internal static partial class BackupStore
    {
        public static string Root
        {
            get
            {
#if DRIV_STORAGE_TEST
                // The separate filesystem test host has no fallback to the user's backup store.
                return StorageFaultChecks.Sandbox;
#else
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (String.IsNullOrEmpty(local) || !Path.IsPathRooted(local) || local.StartsWith(@"\\"))
                    throw new IOException("Недоступен локальный профиль Windows для резервных копий.");
                return Path.Combine(local, "DriverScope", "Backups");
#endif
            }
        }

        static string Packages { get { return Path.Combine(Root, "Packages"); } }
        static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
        // The compiler removes these calls entirely outside the storage test host.
        static partial void Checkpoint(string phase);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern bool SetupGetInfDriverStoreLocationW(string file, IntPtr altPlatform, IntPtr locale,
            StringBuilder buffer, int capacity, out int required);

        static void ValidateInf(string name)
        {
            if (String.IsNullOrEmpty(name) || name.Length > 255 || name.Length <= 4 ||
                !name.EndsWith(".inf", StringComparison.OrdinalIgnoreCase) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                Regex.IsMatch(name, @"^(?:con|nul|prn|aux|(?:com|lpt)[0-9¹²³])\s*\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                throw new InvalidDataException("Для этого устройства нет доступного имени INF.");
        }

        static string StoreInf(string published)
        {
            ValidateInf(published);
            var path = new StringBuilder(260);
            int size;
            if (!SetupGetInfDriverStoreLocationW(published, IntPtr.Zero, IntPtr.Zero, path, path.Capacity, out size))
                throw new IOException("Не удалось найти пакет " + published + " в хранилище драйверов Windows. " +
                    new Win32Exception(Marshal.GetLastWin32Error()).Message);
            string inf = Path.GetFullPath(path.ToString());
            string repository = Path.Combine(Environment.SystemDirectory, "DriverStore", "FileRepository");
            if (!IgnoreCase.Equals(Path.GetDirectoryName(Path.GetDirectoryName(inf)), repository))
                throw new IOException("Расположение пакета не соответствует хранилищу Windows.");
            ValidateInf(Path.GetFileName(inf));
            CheckChain(inf);
            return inf;
        }

        static FileAttributes NoLink(string path)
        {
            var flags = File.GetAttributes(path);
            if ((flags & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Ссылки и точки повторного анализа в пути резервной копии не поддерживаются.");
            return flags;
        }

        static void CheckChain(string path)
        {
            string parent = Path.GetDirectoryName(path);
            if (!String.IsNullOrEmpty(parent)) CheckChain(parent);
            NoLink(path);
        }

        static void EnsureDirectory(string path)
        {
            string parent = Path.GetDirectoryName(path);
            if (!String.IsNullOrEmpty(parent)) EnsureDirectory(parent);
            if (!Directory.Exists(path)) Directory.CreateDirectory(path);
            NoLink(path);
        }

        static IEnumerable<string> Files(string folder)
        {
            NoLink(folder);
            foreach (string entry in Directory.EnumerateFileSystemEntries(folder))
            {
                if ((NoLink(entry) & FileAttributes.Directory) == 0) yield return entry;
                else foreach (string file in Files(entry)) yield return file;
            }
        }

        static string Hex(byte[] bytes)
        {
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }

        // Hash each file and its exact relative path. Re-enumerating the tree at
        // verification time catches added files as well as missing or changed files.
        static string Fingerprint(string folder)
        {
            CheckChain(folder);
            var index = new StringBuilder();
            using (var hash = SHA256.Create())
            {
                foreach (string path in Files(folder).OrderBy(f => f, StringComparer.Ordinal))
                {
                    NoLink(path);
                    using (var file = File.OpenRead(path))
                        index.Append(Hex(hash.ComputeHash(file))).Append("  ").Append(path.Substring(folder.Length + 1)).Append('\n');
                }
                if (index.Length == 0) throw new InvalidDataException("Пустой пакет драйвера.");
                return Hex(hash.ComputeHash(Encoding.UTF8.GetBytes(index.ToString())));
            }
        }

        static void RemoveStage(string path)
        {
            if (!IgnoreCase.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Packages) ||
                !Regex.IsMatch(Path.GetFileName(path), @"\A\.stage-[a-f0-9]{32}\z")) return;
            CheckChain(path);
            RemoveContents(path);
        }

        static void RemoveContents(string folder)
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(folder))
            {
                if ((NoLink(path) & FileAttributes.Directory) == 0) File.Delete(path);
                else RemoveContents(path);
            }
            Directory.Delete(folder, false);
        }

        static void CopyPackage(string source, BackupRecord record)
        {
            string stage = Path.Combine(Packages, ".stage-" + Guid.NewGuid().ToString("N"));
            if (Directory.Exists(stage)) throw new IOException("Занят временный каталог копирования.");
            Directory.CreateDirectory(stage);
            try
            {
                CheckChain(stage);
                Checkpoint("staging");
                foreach (string path in Files(source))
                {
                    string target = Path.Combine(stage, path.Substring(source.Length + 1));
                    EnsureDirectory(Path.GetDirectoryName(target));
                    using (var input = File.OpenRead(path))
                    using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        input.CopyTo(output);
                        output.Flush(true);
                        Checkpoint("copied");
                    }
                }
                RequireInf(stage, record.OriginalInf);
                if (Fingerprint(stage) != record.Digest)
                    throw new InvalidDataException("Не удалось подтвердить целостность скопированного пакета.");
                Directory.Move(stage, record.Folder);
                Checkpoint("package");
            }
            finally
            {
                if (Directory.Exists(stage))
                {
                    try { RemoveStage(stage); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        static string ManifestPath(string key)
        {
            Guid id;
            if (!Guid.TryParseExact(key, "D", out id) || id == Guid.Empty || key != id.ToString("D"))
                throw new InvalidDataException("Неверный идентификатор копии.");
            return Path.Combine(Root, key + ".xml");
        }

        // Validate the serialized size, including XML escapes, with the same reader
        // that will open the backup. Do this before creating any package or manifest.
        static byte[] EncodeManifest(BackupRecord r)
        {
            using (var buffer = new MemoryStream())
            {
                WriteManifest(buffer, r);
                buffer.Position = 0;
                ReadManifest(buffer, r.Key);
                return buffer.ToArray();
            }
        }

        static void Write(BackupRecord r, byte[] manifest)
        {
            string target = ManifestPath(r.Key);
            string temp = target + ".tmp";
            bool staged = false;
            try
            {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    staged = true;
                    output.Write(manifest, 0, manifest.Length);
                    output.Flush(true);
                    Checkpoint("temporary");
                }
                File.Move(temp, target);
                staged = false;
                Checkpoint("committed");
            }
            finally
            {
                if (staged)
                {
                    try { CheckChain(temp); File.Delete(temp); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        internal static void WriteManifest(Stream output, BackupRecord r)
        {
            using (var writer = XmlWriter.Create(output, new XmlWriterSettings { Indent = true }))
            {
                writer.WriteStartElement("DriverScopeBackup");
                writer.WriteAttributeString("format", "1");
                writer.WriteAttributeString("key", r.Key);
                writer.WriteAttributeString("created", r.Created.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture));
                writer.WriteAttributeString("name", r.Name);
                writer.WriteAttributeString("device", r.DeviceId);
                writer.WriteAttributeString("provider", r.Provider);
                writer.WriteAttributeString("version", r.Version);
                writer.WriteAttributeString("date", r.Date);
                writer.WriteAttributeString("inf", r.Inf);
                writer.WriteAttributeString("original", r.OriginalInf);
                writer.WriteAttributeString("sha256", r.Digest);
                writer.WriteEndElement();
            }
        }

        static BackupRecord Read(string key)
        {
            string path = ManifestPath(key);
            CheckChain(path);
            using (var file = File.OpenRead(path)) return ReadManifest(file, key);
        }

        internal static BackupRecord ReadManifest(Stream file, string key)
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 65536 };
            var doc = new XmlDocument { XmlResolver = null };
            using (var reader = XmlReader.Create(file, settings)) doc.Load(reader);
            var xml = doc.DocumentElement;
            DateTime created;
            if (xml == null || xml.Name != "DriverScopeBackup" || xml.GetAttribute("format") != "1" ||
                xml.NamespaceURI.Length != 0 || xml.HasChildNodes ||
                !xml.HasAttribute("name") || !xml.HasAttribute("provider") ||
                !xml.HasAttribute("version") || !xml.HasAttribute("date") ||
                xml.GetAttribute("key") != key || String.IsNullOrWhiteSpace(xml.GetAttribute("device")) ||
                !Regex.IsMatch(xml.GetAttribute("sha256"), @"\A[a-f0-9]{64}\z") ||
                !DateTime.TryParseExact(xml.GetAttribute("created"), "o", CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out created))
                throw new InvalidDataException("Повреждено описание резервной копии.");
            ValidateInf(xml.GetAttribute("inf"));
            ValidateInf(xml.GetAttribute("original"));
            return new BackupRecord {
                Key = key, Created = created.ToLocalTime(), Name = xml.GetAttribute("name"),
                DeviceId = xml.GetAttribute("device"), Version = xml.GetAttribute("version"),
                Provider = xml.GetAttribute("provider"), Date = xml.GetAttribute("date"),
                Inf = xml.GetAttribute("inf"), OriginalInf = xml.GetAttribute("original"), Digest = xml.GetAttribute("sha256")
            };
        }

        public static List<BackupRecord> ReadAll()
        {
            var result = new List<BackupRecord>();
            if (!Directory.Exists(Root)) return result;
            CheckChain(Root);
            foreach (string file in Directory.EnumerateFiles(Root, "*.xml"))
            {
                // The .NET Framework three-character wildcard also matches .xmlx, etc.
                if (!IgnoreCase.Equals(Path.GetExtension(file),".xml")) continue;
                try { result.Add(Read(Path.GetFileNameWithoutExtension(file))); }
                catch (InvalidDataException) { }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (XmlException) { }
            }
            return result.OrderByDescending(r => r.Created).ToList();
        }

        static bool Same(BackupRecord a, BackupRecord b)
        {
            return a.Digest == b.Digest && IgnoreCase.Equals(a.OriginalInf, b.OriginalInf) &&
                IgnoreCase.Equals(a.DeviceId, b.DeviceId) && IgnoreCase.Equals(a.Inf, b.Inf) &&
                a.Version == b.Version && a.Date == b.Date && a.Provider == b.Provider;
        }

        static string RequireInf(string folder, string name)
        {
            string inf = Path.Combine(folder, name);
            CheckChain(inf);
            if ((NoLink(inf) & FileAttributes.Directory) != 0 || new FileInfo(inf).Length == 0)
                throw new InvalidDataException("В пакете отсутствует ожидаемый файл INF или он пуст.");
            return inf;
        }

        static string CheckPackage(BackupRecord r)
        {
            string inf = RequireInf(r.Folder, r.OriginalInf);
            if (Fingerprint(r.Folder) != r.Digest)
                throw new InvalidDataException("Пакет резервной копии изменён или повреждён. Проверка SHA-256 не пройдена.");
            return inf;
        }

        // Integrity is not a trust decision. Restoring still requires Windows
        // signature checks, exact device matching, and explicit user consent.
        public static string Verify(BackupRecord record)
        {
            if (record == null) throw new ArgumentNullException("record");
            var stored = Read(record.Key);
            if (!Same(stored, record) || stored.Name != record.Name || stored.Created != record.Created)
                throw new InvalidDataException("Описание резервной копии изменилось. Обновите список.");
            return CheckPackage(stored);
        }

        public static BackupRecord Save(Device device)
        {
            if (device == null || String.IsNullOrWhiteSpace(device.Id))
                throw new InvalidDataException("Нет идентификатора устройства для резервного копирования.");
            using (var gate = new Mutex(false, @"Local\DriverScope.BackupWriter.1"))
            {
                try
                {
                    if (!gate.WaitOne(TimeSpan.FromSeconds(60)))
                        throw new IOException("Другая копия driv уже сохраняет драйверы. Повторите попытку позже.");
                }
                catch (AbandonedMutexException) { }
                try
                {
                    string inf = StoreInf(device.Inf);
                    string folder = Path.GetDirectoryName(inf);
                    var record = new BackupRecord {
                        Key = Guid.NewGuid().ToString("D"), Created = DateTime.Now,
                        Name = device.Name ?? "", DeviceId = device.Id, Provider = device.Provider ?? "",
                        Version = device.Version ?? "", Date = device.Date ?? "", Inf = device.Inf,
                        OriginalInf = Path.GetFileName(inf), Digest = Fingerprint(folder)
                    };
                    return Publish(folder, record);
                }
                finally { gate.ReleaseMutex(); }
            }
        }

        static BackupRecord Publish(string folder, BackupRecord record)
        {
            var manifest = EncodeManifest(record);
            EnsureDirectory(Packages);
            if (Directory.Exists(record.Folder)) CheckPackage(record);
            else
            {
                RequireInf(folder, record.OriginalInf);
                CopyPackage(folder, record);
            }
            var existing = ReadAll().FirstOrDefault(old => Same(record, old));
            if (existing != null) return existing;
            Write(record, manifest);
            return Read(record.Key);
        }
    }
}

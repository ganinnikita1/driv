using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;

// All runners embed the same release identity. Keep the executable open
// without write/delete sharing from verification through the end of the run.
internal static class ReleasePin
{
    static readonly bool Tcg = Environment.GetEnvironmentVariable("DS_TCG") == "1";
    internal static readonly TimeSpan Startup = TimeSpan.FromMinutes(Tcg ? 15 : 3);
    internal static readonly TimeSpan Search = TimeSpan.FromMinutes(Tcg ? 25 : 5);

    internal static FileStream Open(string path, Action<string> log)
    {
        string version, expected;
        using (var pin = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("ReleasePin.txt")))
        {
            version = pin.ReadLine();
            expected = pin.ReadLine();
            if (String.IsNullOrWhiteSpace(version) || String.IsNullOrWhiteSpace(expected) ||
                expected.Length != 64 || !String.IsNullOrWhiteSpace(pin.ReadToEnd()))
                throw new InvalidDataException("Malformed release pin.");
        }
        var file = File.OpenRead(path);
        try
        {
            string actual;
            using (var hash = SHA256.Create())
                actual = BitConverter.ToString(hash.ComputeHash(file)).Replace("-", "");
            if (!String.Equals(expected,actual,StringComparison.OrdinalIgnoreCase) ||
                AssemblyName.GetAssemblyName(path).Version.ToString() != version)
                throw new InvalidDataException("Unexpected driv.exe or release metadata. Expected " + version + " SHA-256 " + expected);
            log("release driv.exe " + version + " sha256=" + actual);
            return file;
        }
        catch { file.Dispose(); throw; }
    }
}

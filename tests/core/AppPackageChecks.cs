using System;
using System.Linq;

namespace DriverScope
{
    // Pure tests. No registry access, source queries, browser calls or child processes.
    internal static class AppPackageChecks
    {
        static int passed;
        static void Check(bool success, string title)
        {
            if (!success) throw new Exception("FAIL: " + title);
            ++passed;
        }

        static bool Reject(AppPackage app)
        {
            try { AppPackages.InstallArguments(app); }
            catch (ArgumentException) { return true; }
            return false;
        }

        static AppPackage Package(string id, string packageId, string source, string site)
        {
            var app = AppPackages.Catalog().Single(p => p.Id == id);
            Check(app.CanInstall && !app.WebOnly && app.PackageId == packageId && app.Source == source,
                "exact package and source for " + id);
            Check(app.Site == site && new Uri(app.TermsUrl).Scheme == "https", "official links for " + id);
            Check(AppPackages.InstallArguments(app) == "install --id " + packageId + " --exact --source " + source +
                " --no-upgrade --silent --disable-interactivity --accept-package-agreements --accept-source-agreements",
                "pinned ID and source, no arbitrary switches for " + id);
            return app;
        }

        public static int Run()
        {
            passed = 0;
            var catalog = AppPackages.Catalog();
            Check(catalog.Length == 5, "only approved applications");
            var chrome = Package("chrome", "Google.Chrome", "winget", "https://www.google.com/chrome/");
            var chatgpt = Package("chatgpt", "9PLM9XGG6VKS", "msstore", "https://apps.microsoft.com/detail/9plm9xgg6vks");
            var happ = Package("happ", "Happ.Happ", "winget", "https://happ.info/en/");
            var deepseek = Package("deepseek", "DeepSeek.DeepSeekHarness", "winget", "https://www.deepseek.com/en/download/");
            var telegram = Package("telegram", "Telegram.TelegramDesktop", "winget", "https://desktop.telegram.org/");
            Check(AppPackages.StoreTermsUrl == "https://aka.ms/microsoft-store-terms-of-transaction", "store terms");
            catalog[0] = new AppPackage("chrome", "Google Chrome", "Google.Chrome --force", "winget", chrome.Site, chrome.TermsUrl);
            Check(!AppPackages.Catalog().Contains(catalog[0]), "catalog cannot be replaced externally");
            Check(Reject(catalog[0]) && Reject(null), "reject invented package and missing package");
            Check(Reject(new AppPackage(chrome.Id, chrome.Name, chrome.PackageId, "msstore", chrome.Site, chrome.TermsUrl)),
                "reject substitute source");

            Check(AppPackages.Matches(chrome, "key", "Google Chrome", "Google LLC"), "Chrome stable");
            Check(!AppPackages.Matches(chrome, "key", "Google Chrome Beta", "Google LLC"), "separate Chrome channels");
            Check(!AppPackages.Matches(chrome, "key", "Google Chrome", "Example"), "different Chrome publisher");
            Check(!AppPackages.Matches(chatgpt, "key", "ChatGPT", "OpenAI"), "require Store package identity");
            Check(AppPackages.Matches(happ, "{3E689CEA-B2C3-401F-B42E-0FB22A105679}_is1", null, null), "Happ product code");
            Check(AppPackages.Matches(happ, "key", "Happ - Proxy Utility 2.0", "Happ"), "Happ display name");
            Check(!AppPackages.Matches(happ, "key", "Hub", "Happ"), "Hub is not Happ");
            Check(AppPackages.Matches(deepseek, "1bf39983-50d0-5fe0-9ef4-cece76f67c5e", null, null), "DeepSeek product code");
            Check(AppPackages.Matches(deepseek, "key", "DeepSeek Harness 0.1.7-rc.1", "DeepSeek"), "DeepSeek preview");
            Check(!AppPackages.Matches(deepseek, "key", "DeepSeek Desktop", "Example"), "ignore unrelated wrappers");
            Check(AppPackages.Matches(telegram, "key", "Telegram Desktop 7.5.4 x64", "Telegram FZ-LLC"), "Telegram Desktop version");
            Check(!AppPackages.Matches(telegram, "key", "Telegram Desktop Proxy", "Telegram FZ-LLC"), "exclude helper tools");

            var ok = AppPackages.Interpret(0, true);
            Check(ok.Success && !ok.AlreadyInstalled && !ok.NeedsRestart, "successful local confirmation");
            Check(!AppPackages.Interpret(0, false).Success, "exit code alone does not confirm registration");
            Check(AppPackages.Interpret(unchecked((int)0x8A150061), false).AlreadyInstalled, "no upgrade");
            Check(AppPackages.Interpret(unchecked((int)0x8A15010D), false).AlreadyInstalled, "already installed by installer");
            Check(!AppPackages.Interpret(unchecked((int)0x8A15002B), false).Success, "no update without local registration");
            Check(AppPackages.Interpret(unchecked((int)0x8A15002B), true).AlreadyInstalled, "no update after concurrent installation");
            var reboot = AppPackages.Interpret(3010, false);
            Check(reboot.Success && reboot.NeedsRestart, "successful installation needs restart");
            var retry = AppPackages.Interpret(unchecked((int)0x8A15010A), false);
            Check(!retry.Success && retry.NeedsRestart, "restart before retrying");
            Check(!AppPackages.Interpret(1223, true).Success, "cancelled UAC");
            Check(!AppPackages.Interpret(unchecked((int)0x8A150011), true).Success, "hash mismatch is a failure");
            var unknown = AppPackages.Interpret(unchecked((int)0xCAFED00D), true);
            Check(!unknown.Success && unknown.Message.Contains("0xCAFED00D"), "preserve unexpected HRESULT");
            return passed;
        }
    }
}

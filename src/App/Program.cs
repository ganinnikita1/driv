using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media.Imaging;

[assembly: AssemblyTitle("driv")]
[assembly: AssemblyProduct("driv")]
[assembly: AssemblyDescription("Проверка драйверов устройств Windows")]
[assembly: AssemblyVersion(DriverScope.BuildInfo.AssemblyVersion)]
[assembly: AssemblyFileVersion(DriverScope.BuildInfo.AssemblyVersion)]
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]

namespace DriverScope
{
    internal static class Program
    {
        public static BitmapFrame Icon;

        [STAThread]
        static int Main(string[] args)
        {
            try
            {
                var app = Setup();
                if (args.Length == 0 || (args.Length==1 && args[0]=="--watch"))
                    return WatchSession.Run(app,args.Length==1);
                Guid id;
                int revision;
                if (args[0] == "--batch")
                    return QueueView.Valid(args) ? QueueView.Start(app,args.Skip(1).ToArray()) : 2;
                if (Recovery.ValidCommand(args)) return Installer.Run(app, Guid.Empty, 0, args);
                if (args.Length != 3 || args[0] != "--install" || !Guid.TryParseExact(args[1], "D", out id) ||
                    id == Guid.Empty || !Int32.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out revision) || revision <= 0)
                    return 2;
                return Installer.Run(app, id, revision);
            }
            catch (Exception e)
            {
                MessageBox.Show(e.GetBaseException().Message, "driv", MessageBoxButton.OK, MessageBoxImage.Error);
                return 2;
            }
        }

        public static Application Setup()
        {
            Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
            System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.Tls12;
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            app.Resources = (ResourceDictionary)Load("Theme.xaml");
            Appearance.Initialize();
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("driv.ico"))
            {
                var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                Icon = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
                Icon.Freeze();
            }
            return app;
        }

        public static object Load(string name)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
                return XamlReader.Load(stream);
        }

        public static void Open(Window owner, string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception e) { MessageBox.Show(owner, e.Message, "Не удалось открыть страницу"); }
        }
    }
}

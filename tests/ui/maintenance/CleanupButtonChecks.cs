#if !DRIV_CLEANUP_TEST
#error Test profile redirection must be enabled
#endif
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
namespace DriverScope
{
    internal static class CleanupChecks
    {
        internal static readonly string Profile=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"fixture");
        internal static Action<string> BeforeOpen;
        static readonly HashSet<string> allowed=new HashSet<string>(StringComparer.Ordinal);
        static int checks,denied,opened,cleanCalls,binCalls,confirmCalls;
        static bool permit;
        static Window win;
        static void Check(bool state,string text)
        {
            if (!state) throw new Exception("Check failed: "+text);
            ++checks;
        }
        static Exception Blocked()
        {
            ++denied;
            return new Exception("Forbidden operation");
        }
        static string Make(string folder,string name,int bytes,bool candidate,bool old=true)
        {
            if(!folder.StartsWith(Profile+"\\",StringComparison.Ordinal) || !Directory.Exists(folder)) throw Blocked();
            string path=Path.Combine(folder,name);
            using(var output=File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                output.Write(new byte[bytes],0,bytes);
            if(old)
            {
                var stamp=DateTime.UtcNow.AddDays(-16);
                File.SetCreationTimeUtc(path,stamp);
                File.SetLastWriteTimeUtc(path,stamp);
            }
            if(candidate)allowed.Add(@"\\?\"+path);
            return path;
        }
        static T Get<T>(string id) where T:class {return (T)win.FindName(id);}
        static CheckBox Box(string id)
        {
            return Get<StackPanel>("DiskRows").Children.OfType<Border>().SelectMany(b=>((DockPanel)b.Child).Children.OfType<CheckBox>())
                .Single(c=>AutomationProperties.GetAutomationId(c)==id);
        }
        static void Click()
        {
            Get<Button>("CleanDisk").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        static void Finish(string expected)
        {
            var sw=Stopwatch.StartNew();
            while(!Get<Button>("SetupClose").IsEnabled && sw.ElapsedMilliseconds<8000)
            {
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                Thread.Sleep(3);
            }
            Check(Get<Button>("SetupClose").IsEnabled,"cleaning finished");
            Check(!win.IsVisible && !win.IsActive,"dialog never shown");
            var result=Get<TextBlock>("DiskResult");
            Check(result.Visibility==Visibility.Visible,"visible result property");
            if(result.Text!=expected)throw new Exception("Unexpected result "+result.Text);
            Check(result.Text==expected,"exact result");
            Console.WriteLine("PASS "+result.Text);
        }
        static SetupServices Services()
        {
            var s=new SetupServices {
                Elevated=()=>false,HasManager=()=>false,Installed=a=>Task.FromResult(false),
                Install=a=>{throw Blocked();},Scan=()=>{throw Blocked();},Processes=()=>{throw Blocked();},
                Trim=p=>{throw Blocked();},CloseProcess=p=>{throw Blocked();},Licenses=()=>{throw Blocked();},
                Windows=()=>{throw Blocked();},Shell=()=>{throw Blocked();},Confirm=(w,message)=>{throw Blocked();},
                EmptyBin=()=>{++binCalls;return Task.FromResult("FakeBin");},
                ConfirmMaintenance=(w,message)=>{++confirmCalls;return permit;}
            };
            var real=s.Clean;
            s.Clean=(t,h,d)=>{++cleanCalls;return real(t,h,d);};
            return s;
        }

        static void Execute()
        {
            var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
            app.Resources=(ResourceDictionary)Program.Load("Theme.xaml");
            Appearance.Apply(true);
            Thread.CurrentThread.CurrentCulture=CultureInfo.GetCultureInfo("ru-RU");
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var baseDir=AppDomain.CurrentDomain.BaseDirectory;
            var arch=new DirectoryInfo(baseDir.TrimEnd(Path.DirectorySeparatorChar));
            var run=arch.Parent;
            const string prefix="driv-mt-";
            Guid id;
            Check(arch.Name==(IntPtr.Size==8?"x64":"x86") && run!=null && run.Parent!=null &&
                run.Name.StartsWith(prefix,StringComparison.Ordinal) && Guid.TryParseExact(run.Name.Substring(prefix.Length),"N",out id) &&
                String.Equals(run.Parent.FullName.TrimEnd('\\'),Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase),"private test directory under TEMP");
            for(var part=arch;part!=null;part=part.Parent)
                if((part.Attributes & FileAttributes.ReparsePoint)!=0) throw Blocked();
            Check(!Profile.StartsWith(@"\\") && Path.GetFullPath(Profile)==Profile &&
                !Directory.Exists(Profile) && !File.Exists(Profile),"new fixture root");
            BeforeOpen=path=>{
                if(!path.StartsWith(@"\\?\"+Profile+@"\AppData\Local\",StringComparison.Ordinal) || !allowed.Contains(path))
                    throw Blocked();
                Interlocked.Increment(ref opened);
            };
            var local=Path.Combine(Profile,@"AppData\Local");
            var temp=Directory.CreateDirectory(Path.Combine(local,"Temp")).FullName;
            var explorer=Directory.CreateDirectory(Path.Combine(local,@"Microsoft\Windows\Explorer")).FullName;
            var directX=Directory.CreateDirectory(Path.Combine(local,@"D3DSCache\abcdef1234567890")).FullName;
            var downloads=Directory.CreateDirectory(Path.Combine(Profile,"Downloads")).FullName;
            var sub=Directory.CreateDirectory(Path.Combine(temp,"nested")).FullName;
            const string cacheName="777cb194-860f-4716-8adc-75041bba7b77.dxcache";
            string tmp=Make(temp,"old.tmp",1024,true),thumb=Make(explorer,"thumbcache_256.db",2048,true,false),
                shader=Make(directX,cacheName,4096,true,false);
            var sentinels=new[]{Make(temp,"recent.tmp",100,false,false),Make(temp,"report.txt",100,false),
                Make(sub,"nested.tmp",100,false),Make(downloads,"old.tmp",100,false),
                Make(explorer,"unknown.db",100,false),Make(directX,"personal.dxcache",100,false)};
            var boundary=DiskCleanup.Shaders();
            Check(boundary.Count==1 && boundary.Bytes==4096 && boundary.Available && !boundary.Partial,"profile sentinel recognized");
            win=new SetupCenter(null,false,Services()).View;
            win.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Get<RadioButton>("DiskPage").IsChecked=true;
            var clean=Get<Button>("CleanDisk");
            Check(clean.IsEnabled && Box("CleanTemp").IsChecked==true && Box("CleanThumbs").IsChecked==true &&
                Box("CleanShaders").IsChecked==true && Box("CleanBin").IsChecked==false,"default choices");
            Click();Click();
            Check(cleanCalls==1 && !clean.IsEnabled,"busy click suppressed");
            Finish("Удалено файлов — 3  ·  7 КБ");
            Check(!File.Exists(tmp) && !File.Exists(thumb) && !File.Exists(shader) && opened==3,"all selected removed");
            Check(sentinels.All(File.Exists) && confirmCalls==0 && binCalls==0,"protected files untouched");
            Click();Finish("Удалено файлов — 0  ·  0 Б");
            Check(opened==3 && cleanCalls==2,"idempotence");
            tmp=Make(temp,"again.tmp",1024,true);
            thumb=Make(explorer,"thumbcache_96.db",2048,true,false);
            shader=Make(directX,cacheName,4096,true,false);
            Box("CleanTemp").IsChecked=false;
            Box("CleanShaders").IsChecked=false;
            Click();Finish("Удалено файлов — 1  ·  2 КБ");
            Check(File.Exists(tmp) && !File.Exists(thumb) && File.Exists(shader) && opened==4,"only thumbnails");
            Check(Box("CleanTemp").IsChecked==false && Box("CleanShaders").IsChecked==false,"preserve choice");
            Box("CleanThumbs").IsChecked=false;
            Check(!clean.IsEnabled,"no categories");
            Click();
            Check(cleanCalls==3,"empty selection blocked");
            Box("CleanShaders").IsChecked=true;
            Box("CleanBin").IsChecked=true;
            Click();Finish("Очистка отменена.");
            Check(cleanCalls==3 && confirmCalls==1 && binCalls==0 && Box("CleanBin").IsChecked==false &&
                File.Exists(shader),"bin refusal aborts cleanup");
            Click();Finish("Удалено файлов — 1  ·  4 КБ");
            Check(!File.Exists(shader) && File.Exists(tmp),"only shader");
            Box("CleanShaders").IsChecked=false;
            Box("CleanTemp").IsChecked=true;
            using(var locked=File.Open(tmp,FileMode.Open,FileAccess.Read,FileShare.None))
            {
                Click();Finish("Удалено файлов — 0  ·  0 Б  ·  Пропущено — 1  ·  Очистка неполная.");
                Check(File.Exists(tmp),"in use file untouched");
            }
            Click();Finish("Удалено файлов — 1  ·  1 КБ");
            Check(!File.Exists(tmp) && sentinels.All(f=>File.Exists(f) && new FileInfo(f).Length==100),"unlock retry");
            Box("CleanTemp").IsChecked=false;
            Box("CleanBin").IsChecked=true;
            permit=true;
            Click();Finish("FakeBin");
            Check(confirmCalls==2 && binCalls==1 && cleanCalls==6 && opened==7 && denied==0,"bin isolated and no system calls");
            Check(!clean.IsEnabled && Box("CleanBin").IsChecked==false,"no retained bin consent");
            win.Close();
            Check(app.Windows.Count==0,"no orphan windows");
            Console.WriteLine("PASS architecture="+(IntPtr.Size==8?"x64":"x86")+" checks="+checks+" cleanCalls="+cleanCalls+
                " protected=6 realBin=0 forbidden="+denied+" visibleWindows=0");
            app.Shutdown();
        }
        [STAThread]
        public static int Main()
        {
            Console.OutputEncoding=new System.Text.UTF8Encoding(false);
            try {Execute();return 0;}
            catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DriverScope
{
    // Test-only host and data. Nothing in this executable can read real backups.
    static class Program
    {
        public static BitmapFrame Icon {get{return null;}}
        public static object Load(string name)
        {
            using (var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream(name)) return XamlReader.Load(stream);
        }
    }
    sealed class ComputerSnapshot { public List<Device> Devices=new List<Device>(); }
    sealed class Device { public string Id,Version,Date,Name,Inf,ClassName; }
    sealed class BackupRecord { public string DeviceId,Version,Date,Name,Inf,Provider; }
    static class Recovery {public static bool Firmware(Device d) {return String.Equals("Firmware",d.ClassName,StringComparison.OrdinalIgnoreCase);}}
    static class Review {public static string Show(string s){return String.IsNullOrWhiteSpace(s) ? "—" : s;}}

    static class BackupActionChecks
    {
        sealed class VirtualSource:PresentationSource
        {
            public override Visual RootVisual {get;set;}
            public override bool IsDisposed {get{return false;}}
            protected override CompositionTarget GetCompositionTargetCore(){return null;}
        }
        public static readonly List<BackupRecord> Records=new List<BackupRecord>();
        static readonly ComputerSnapshot pc=new ComputerSnapshot();
        static int failed,passed;
        static void Check(bool state,string note)
        {
            Console.WriteLine((state?"PASS ":"FAIL ")+note);
            if (state) ++passed; else ++failed;
        }
        static void Drain()
        {
            var frame=new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));
            Dispatcher.PushFrame(frame);
        }
        static void Invoke(Button button)
        {
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
        }
        static void Test(string name,int current,Action<ListBox,TextBox> change,bool queued,int expected)
        {
            var view=new BackupView(null,pc,null,false);
            var w=view.VirtualWindow;
            bool closed=false;
            w.Closed+=(s,e)=>closed=true;
            var list=(ListBox)w.FindName("Records");
            var query=(TextBox)w.FindName("Query");
            var button=(Button)w.FindName("Restore");
            list.SelectedIndex=current;
            Drain();
            if (button.IsEnabled!=(current==0 || current==1)) throw new Exception("Invalid initial state "+name);
            if (queued) Invoke(button);
            if (closed) throw new Exception("Expected async invocation");
            if (change!=null) change(list,query);
            var selection=list.SelectedItem as BackupRecord;
            bool enabled=button.IsEnabled;
            if (!queued) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Drain();
            Check(view.Choice==(expected<0?null:Records[expected]) && closed==(expected>=0),
                name+" selected="+(selection==null?"null":selection.Name)+" enabled="+enabled+" closed="+closed+
                " returned="+(view.Choice==null?"null":view.Choice.Name));
            if (!closed) w.Close();
        }
        static void KeyboardAndRetry()
        {
            var view=new BackupView(null,pc,null,false);
            var w=view.VirtualWindow;
            var list=(ListBox)w.FindName("Records");
            var query=(TextBox)w.FindName("Query");
            var button=(Button)w.FindName("Restore");
            Drain();
            Invoke(button);
            query.Text="Bravo";
            Drain();
            Check(view.Choice==null && button.IsEnabled && list.SelectedItem==Records[1],"stale invoke keeps window open for new choice");
            query.Clear();
            Drain();
            Check(list.SelectedItem==Records[1],"selected row survives clearing filter");
            list.SelectedIndex=0;
            Drain();
            var key=new KeyEventArgs(Keyboard.PrimaryDevice,new VirtualSource(),0,Key.Enter){RoutedEvent=Keyboard.KeyDownEvent};
            button.RaiseEvent(key);
            Drain();
            Check(view.Choice==Records[0] && key.Handled,"Enter after manual selection");
            if(view.Choice==null) w.Close();
        }
        static void PendingActions()
        {
            var view=new BackupView(null,pc,null,false);
            var w=view.VirtualWindow;
            var list=(ListBox)w.FindName("Records");
            var button=(Button)w.FindName("Restore");
            Drain();
            list.SelectedIndex=1;
            Invoke(button);
            list.SelectedIndex=0;
            Drain();
            Check(view.Choice==null,"interleaved selection and invoke");
            list.SelectedIndex=1;
            Invoke(button);
            Drain();
            Check(view.Choice==Records[1],"fresh invoke immediately after new choice");
            if(view.Choice==null) w.Close();

            view=new BackupView(null,pc,null,false);
            w=view.VirtualWindow;
            Drain();
            Invoke((Button)w.FindName("Restore"));
            w.Close();
            Drain();
            Check(view.Choice==null,"cancel beats queued invoke");
        }

        [STAThread] static int Main()
        {
            var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
            app.Resources=(ResourceDictionary)Program.Load("Theme.xaml");
            foreach (string name in new[]{"Alpha","Bravo","Same","Firmware","Missing"})
            {
                var d=new Device {Name=name,Id="id-"+name,Inf=name+".inf",Version="2.0.0.0",Date="2025",ClassName=name=="Firmware"?"Firmware":"Net"};
                if(name!="Missing") pc.Devices.Add(d);
                Records.Add(new BackupRecord {Name=name,DeviceId=d.Id,Inf=d.Inf,Version=name=="Same"?d.Version:"1.0.0.0",Date=d.Date,Provider="Common"});
            }
            Test("valid ordinary action",1,null,true,1);
            Test("valid direct action",0,null,false,0);
            for(int i=2;i<5;i++)
            {
                Test("disabled direct "+Records[i].Name,i,null,false,-1);
                Test("delayed to "+Records[i].Name,0,(list,q)=>list.SelectedIndex=i,true,-1);
            }
            Test("delayed to another eligible row",0,(list,q)=>list.SelectedIndex=1,true,-1);
            Test("delayed filter excludes old selection",0,(list,q)=>q.Text="Bravo",true,-1);
            Test("delayed filter no matches",1,(list,q)=>q.Text="Nothing",true,-1);
            Test("delayed filter still includes selected row",1,(list,q)=>q.Text="Common",true,1);
            Test("delayed filter to firmware",1,(list,q)=>q.Text="Firmware",true,-1);
            Test("delayed switch then return",0,(list,q)=>{list.SelectedIndex=1;list.SelectedIndex=0;},true,0);
            KeyboardAndRetry();
            PendingActions();
            Check(app.Windows.Count==0,"no orphan windows");
            Console.WriteLine("Passed "+passed+", failed "+failed);
            return failed==0?0:1;
        }
    }
}

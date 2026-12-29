using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace DriverScope
{
    internal static class Appearance
    {
        const string Settings = @"Software\driv";
        const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        static readonly string[] Values = { "System", "Light", "Dark" };
        static readonly string[] Labels = { "Системная", "Светлая", "Тёмная" };
        static int preference;
        static bool isDark;

        // Only fixed values are accepted, including when a separate elevated window starts.
        static object Read(string path, string name)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(path))
                    return key == null ? null : key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            }
            catch (UnauthorizedAccessException) { return null; }
            catch (System.Security.SecurityException) { return null; }
            catch (System.IO.IOException) { return null; }
        }

        static bool DarkMode()
        {
            return preference == 2 || (preference == 0 && Object.Equals(Read(Personalize, "AppsUseLightTheme"), 0));
        }

        public static void Initialize()
        {
            Choose(Read(Settings, "Theme") as string ?? "Dark");
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                new RoutedEventHandler((sender,e) => UpdateFrame((Window)sender)));
        }

        public static void Attach(Window window, Button picker)
        {
            UpdatePicker(picker);
            picker.Click += delegate { Menu(picker, value => Select(window,value)).IsOpen=true; };
            window.Activated += delegate { RefreshSystemChoice(window); };
            UserPreferenceChangedEventHandler handler = (s,e) => {
                if (!window.Dispatcher.HasShutdownStarted)
                    window.Dispatcher.BeginInvoke(new Action(() => RefreshSystemChoice(window)));
            };
            SystemEvents.UserPreferenceChanged += handler;
            window.Closed += delegate { SystemEvents.UserPreferenceChanged -= handler; };
        }

        static void RefreshSystemChoice(Window owner)
        {
            // Modal views use the palette in effect when they were opened.
            if (preference != 0 || !owner.IsActive) return;
            bool next = DarkMode();
            if (next != isDark) Apply(next);
        }

        internal static ContextMenu Menu(Button picker, Action<string> select)
        {
            var menu = new ContextMenu { PlacementTarget=picker, Placement=PlacementMode.Bottom, MinWidth=190, VerticalOffset=3 };
            for (int i=0; i<Values.Length; ++i)
            {
                string value=Values[i];
                var item=new MenuItem { Header=Labels[i], IsChecked=i==preference };
                item.Click += delegate { select(value); };
                menu.Items.Add(item);
            }
            return menu;
        }

        internal static void Choose(string value)
        {
            preference = Math.Max(0,Array.IndexOf(Values,value));
            Apply(DarkMode());
        }

        static void Select(Window owner, string value)
        {
            Choose(value);
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(Settings))
                {
                    if (key == null) throw new UnauthorizedAccessException();
                    key.SetValue("Theme",Values[preference],RegistryValueKind.String);
                }
            }
            catch (Exception ex)
            {
                if (!(ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is System.IO.IOException)) throw;
                MessageBox.Show(owner, "Не удалось сохранить выбор. Тема будет действовать до закрытия приложения.", "Оформление");
            }
        }

        static void UpdatePicker(Button picker)
        {
            picker.CommandParameter = isDark ? "\uE708" : "\uE706";
            picker.Tag = preference==0 ? "Система" : Labels[preference];
            picker.ToolTip = "Оформление · " + Labels[preference];
            System.Windows.Automation.AutomationProperties.SetName(picker,(string)picker.ToolTip);
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        static void UpdateFrame(Window window)
        {
            var picker = window.FindName("ThemePicker") as Button;
            if (picker != null) UpdatePicker(picker);
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            int value = isDark ? 1 : 0;
            if (DwmSetWindowAttribute(handle,20,ref value,sizeof(int)) != 0)
                DwmSetWindowAttribute(handle,19,ref value,sizeof(int));
        }

        static Color Tone(string light, string dark)
        {
            return (Color)ColorConverter.ConvertFromString(isDark ? dark : light);
        }

        static void Put(string name, Brush value)
        {
            value.Freeze();
            Application.Current.Resources[name] = value;
        }

        internal static void Apply(bool dark)
        {
            isDark = dark;
            Action<string,string,string> set = (key,light,night) => Put(key,new SolidColorBrush(Tone(light,night)));
            set("Page",           "#F6F6F6","#000000");
            set("Surface",        "#FFFFFF","#0C0C0C");
            set("Ink",            "#101010","#F7F7F7");
            set("Sub",            "#585858","#B7B7B7");
            set("Blue",           "#202020","#EEEEEE");
            set("Line",           "#C7C7C7","#373737");
            set("ControlEdge",    "#606060","#686868");
            set("PrimaryFill",    "#111111","#F2F2F2");
            set("PrimaryText",    "#FFFFFF","#101010");
            set("Focus",          "#595959","#A9A9A9");
            set("Shade",          "#808080","#808080");
            set("Hover",          "#ECECEC","#202020");
            set("Selection",      "#D8D8D8","#323232");
            set("NavSelection",   "#151515","#EAEAEA");
            set("NavText",        "#F5F5F5","#111111");
            set("Grip",           "#969696","#626262");
            set("GripHot",        "#606060","#939393");
            set("Field",          "#EEEEEE","#141414");
            set("HeroTitle",      "#090909","#FFFFFF");
            set("HeroText",       "#424242","#C6C6C6");
            set("HeroButton",     "#FFFFFF","#161616");
            set("HeroLink",       "#151515","#F2F2F2");
            set("HeroEdge",       "#757575","#656565");
            set("ProgressTrack",  "#E0E0E0","#303030");
            set("Notice",         "#E5E5E5","#202020");
            set("NoticeText",     "#171717","#F2F2F2");
            set("Warning",        "#202020","#E3E3E3");
            set("WarningText",    "#FFFFFF","#111111");
            set("Healthy",        "#ECECEC","#1F1F1F");
            set("HealthyText",    "#303030","#E1E1E1");
            set("Muted",          "#F0F0F0","#1B1B1B");
            set("MutedText",      "#585858","#BDBDBD");
            set("Sidebar",        "#EBEBEB","#090909");
            set("Hero",           "#FFFFFFFF","#111111");
            set("IconTile",       "#F5F5F5","#141414");
            set("IconEdge",       "#B7B7B7","#474747");
            foreach (Window window in Application.Current.Windows) UpdateFrame(window);
        }
    }
}

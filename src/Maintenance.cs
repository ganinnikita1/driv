using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace DriverScope
{
    internal sealed partial class ProcessEntry
    {
        public string Usage {get {return SetupCenter.Size(Bytes);}}
        public string Activity {get {return Hung?"Не отвечает":!CanTrim && !CanClose?"Защищён":HasWindow || CanClose?"С окном":"Фоновый";}}
        public override string ToString() {return Name+" · PID "+Pid+" · "+Usage+" · "+Activity;}
    }

    internal sealed partial class SetupCenter
    {
        bool standardRights,maintenanceBusy,readingMemory;
        readonly bool[] diskSelection={true,true,false,true};
        DiskCategory[] estimate;
        static readonly string[] categoryIds={"CleanTemp","CleanThumbs","CleanBin","CleanShaders"};
        List<ProcessEntry> processes=new List<ProcessEntry>();
        ProcessEntry processTarget;
        bool OnMemory {get {return Item<RadioButton>("MemoryPage").IsChecked==true;}}
        ListBox ProcessList {get {return Item<ListBox>("ProcessList");}}
        ProcessEntry SelectedProcess {get {return ProcessList.SelectedItem as ProcessEntry;}}
        const string BasicRights="Для изменений запустите driv без прав администратора.";

        void InitMaintenance()
        {
            Item<Button>("AnalyzeDisk").Click+=async (s,e)=>await Analyze();
            Item<Button>("CleanDisk").Click+=async (s,e)=>await CleanDisk();
            Item<Button>("OpenBin").Click+=(s,e)=>{
                if (OnDisk && !closed && !maintenanceBusy) Program.Open(View,"shell:RecycleBinFolder");
            };
            ShowDisk(DiskReview.Preview(),false);
            Item<RadioButton>("MemoryPage").Checked+=(s,e)=>SelectPage();
            Item<Button>("RefreshMemory").Click+=async (s,e)=>await RefreshMemory();
            Item<TextBox>("ProcessFilter").TextChanged+=(s,e)=>FilterProcesses();
            Item<CheckBox>("OnlyHung").Checked+=(s,e)=>FilterProcesses();
            Item<CheckBox>("OnlyHung").Unchecked+=(s,e)=>FilterProcesses();
            ProcessList.SelectionChanged+=(s,e)=>{
                // A previously queued UI Automation invocation belongs to the old row.
                var row=SelectedProcess;
                View.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>processTarget=row));
                ProcessSelection();
            };
            Item<Button>("TrimMemory").Click+=async (s,e)=>await ChangeProcess(false);
            Item<Button>("CloseProcess").Click+=async (s,e)=>await ChangeProcess(true);
        }

        void Result(string id,string message)
        {
            var text=Item<TextBlock>(id);
            text.Text=message;
            text.Visibility=Show(!String.IsNullOrEmpty(message));
            if (id=="MemoryResult") Item<TextBlock>("SetupStatus").Visibility=Show(String.IsNullOrEmpty(message));
        }

        void UpdateMaintenance()
        {
            if (closed) return;
            bool available=!maintenanceBusy && !working;
            var clean=Item<Button>("CleanDisk");
            clean.IsEnabled=available && !scanning && standardRights && diskSelection.Any(value=>value);
            var chosen=estimate==null ? new DiskCategory[0] : estimate.Where((_,i)=>i<diskSelection.Length && diskSelection[i]).ToArray();
            clean.Content=chosen.Length>0 && chosen.All(c=>c.Available && !c.Partial) ?
                "Очистить · "+Size(TotalSize(chosen)) : "Очистить";
            Item<Button>("AnalyzeDisk").IsEnabled=available && !scanning;
            Item<StackPanel>("DiskRows").IsEnabled=available && !scanning;
            Item<Button>("RefreshMemory").IsEnabled=available && !readingMemory;
            ProcessList.IsEnabled=available && !readingMemory;
            ProcessSelection();
            if (maintenanceBusy || working) return;
            if (OnDisk) Status(scanning?"Оцениваем размер файлов…":!standardRights?BasicRights:
                diskSelection[2]?"Корзина потребует отдельного подтверждения.":"Выбранные файлы удалятся сразу, минуя корзину.");
            if (OnMemory) Status(readingMemory?"Читаем список процессов…":!standardRights?BasicRights:
                "Освобождение памяти временное. Программа может замедлиться и снова занять память.");
        }

        void Maintenance(bool active,string status)
        {
            maintenanceBusy=active;
            foreach(var name in new[]{"ProgramsPage","ActivationPage","DiskPage","MemoryPage","DiskPanel","MemoryPanel"})
                Item<FrameworkElement>(name).IsEnabled=!active;
            CloseButton.IsEnabled=!active;
            Item<ProgressBar>("SetupProgress").Visibility=Show(active);
            if (active) Status(status);
            UpdateMaintenance();
        }

        static long TotalSize(IEnumerable<DiskCategory> items)
        {
            long total=0;
            foreach(var item in items)
            {
                if(item.Bytes>long.MaxValue-total) return long.MaxValue;
                if(item.Bytes>0)total+=item.Bytes;
            }
            return total;
        }

        void ShowDisk(DiskCategory[] items,bool measured)
        {
            if (items==null || (items.Length!=3 && items.Length!=4) || items.Any(i=>i==null))
                throw new InvalidOperationException("Неполный список категорий.");
            var rows=Item<StackPanel>("DiskRows");
            rows.Children.Clear();
            if (items.Length==3) items=items.Concat(new[]{DiskCleanup.ShaderPreview()}).ToArray();
            estimate=measured?items:null;
            foreach (int i in new[]{0,1,3,2})
            {
                var item=items[i];
                var line=new DockPanel();
                string value=!measured?"—":!item.Available?"Недоступно":(item.Partial?"≈ ":"")+Size(item.Bytes);
                var amount=Label(value,15,true,"Ink");
                amount.Margin=new Thickness(10,0,0,0);
                DockPanel.SetDock(amount,Dock.Right);
                line.Children.Add(amount);
                string count=measured && item.Available?"  ·  "+item.Count.ToString("N0")+" шт.":"";
                var info=new StackPanel();
                info.Children.Add(Label(item.Title+count,15,true,"Ink"));
                var note=Label(item.Description,13,false,"Sub");
                note.Margin=new Thickness(0,4,0,0);
                info.Children.Add(note);
                var check=new CheckBox{IsChecked=diskSelection[i],Content=info};
                AutomationProperties.SetAutomationId(check,categoryIds[i]);
                AutomationProperties.SetName(check,item.Title+" "+value);
                RoutedEventHandler change=(s,e)=>{
                    if (!rows.IsAncestorOf(check) || maintenanceBusy || scanning) return;
                    diskSelection[i]=check.IsChecked==true;
                    UpdateMaintenance();
                };
                check.Checked+=change;
                check.Unchecked+=change;
                line.Children.Add(check);
                rows.Children.Add(new Border {Child=line,Padding=new Thickness(14,10,14,10),BorderBrush=Ink("Line"),
                    BorderThickness=new Thickness(0,rows.Children.Count==0?0:1,0,0)});
            }
            var summary=Item<TextBlock>("DiskSummary");
            var hint=Item<TextBlock>("DiskHint");
            if (!measured)
            {
                summary.Text="Быстрая очистка";
                hint.Text="Можно очистить сразу или сначала оценить объём.";
                return;
            }
            var known=items.Where(i=>i.Available).ToList();
            bool partial=known.Count!=items.Length || items.Any(i=>i.Partial);
            summary.Text=known.Count>0?"Общий объём — "+Size(TotalSize(known)):"Данные недоступны";
            hint.Text=partial?"Оценка неполная. Часть файлов недоступна или пропущена.":
                "Объём всех категорий. Занятые файлы будут пропущены.";
        }

        async Task Analyze()
        {
            if (scanning || !OnDisk || closed || working || maintenanceBusy || confirming) return;
            scanning=true;
            var button=Item<Button>("AnalyzeDisk");
            button.Content="Проверяем…";
            Result("DiskResult","");
            UpdateMaintenance();
            try
            {
                var result=await services.Scan();
                if (!closed) ShowDisk(result,true);
            }
            catch(Exception)
            {
                if (closed) return;
                ShowDisk(DiskReview.Preview(),false);
                Item<TextBlock>("DiskSummary").Text="Не удалось оценить объём";
                Item<TextBlock>("DiskHint").Text="Повторите проверку позже.";
            }
            finally
            {
                scanning=false;
                if (!closed) {button.Content="Проверить ещё раз";UpdateMaintenance();}
            }
        }

        async Task CleanDisk()
        {
            if (!OnDisk || closed || working || maintenanceBusy || confirming || scanning || !standardRights ||
                !Item<Button>("CleanDisk").IsEnabled) return;
            var selected=(bool[])diskSelection.Clone();
            var messages=new List<string>();
            Maintenance(true,"Проверяем выбранные файлы…");
            try
            {
                if (selected[2])
                {
                    bool agreed=services.ConfirmMaintenance(View,
                        "Безвозвратно удалить всё содержимое вашей корзины на диске Windows?\n\n"+
                        "Нажмите «Нет», чтобы отменить очистку всех выбранных категорий.");
                    diskSelection[2]=false;
                    if (!agreed || closed || !OnDisk)
                    {
                        Result("DiskResult","Очистка отменена.");
                        return;
                    }
                    Status("Очищаем корзину…");
                    try {messages.Add(await services.EmptyBin());}
                    catch(Exception) {messages.Add("Не удалось подтвердить очистку корзины.");}
                }
                if (selected[0] || selected[1] || selected[3])
                {
                    Status("Удаляем свободные файлы из выбранных категорий…");
                    var result=await services.Clean(selected[0],selected[1],selected[3]);
                    messages.Add("Удалено файлов — "+result.Count.ToString("N0")+"  ·  "+Size(result.Bytes)+
                        (result.Skipped>0?"  ·  Пропущено — "+result.Skipped.ToString("N0"):"")+
                        (result.Partial?"  ·  Очистка неполная.":""));
                }
            }
            catch(Exception ex) {messages.Add("Очистка не завершена. "+ex.GetBaseException().Message);}
            finally
            {
                diskSelection[2]=false;
                Item<Button>("AnalyzeDisk").Content="Оценить объём";
                ShowDisk(DiskReview.Preview(),false);
                if (messages.Count!=0) Result("DiskResult",String.Join("  ",messages));
                Maintenance(false,"");
            }
        }

        async void RefreshOnOpen() {await RefreshMemory();}

        async Task RefreshMemory(string message=null)
        {
            if (!OnMemory || closed || working || maintenanceBusy || confirming || readingMemory) return;
            readingMemory=true;
            processes.Clear();
            FilterProcesses();
            Result("MemoryResult",message);
            UpdateMaintenance();
            var info=Item<TextBlock>("MemoryInfo");
            var summary=Item<TextBlock>("MemorySummary");
            var bar=Item<ProgressBar>("MemoryUsage");
            summary.Text="Оперативная память";
            info.Text="Проверяем использование памяти…";
            bar.Value=0;
            try
            {
                var snapshot=await services.Processes();
                if (closed) return;
                if (snapshot.Total>0 && snapshot.Available>=0 && snapshot.Available<=snapshot.Total)
                {
                    long used=snapshot.Total-snapshot.Available;
                    bar.Value=100.0*used/snapshot.Total;
                    summary.Text="Занято "+Size(used)+" из "+Size(snapshot.Total)+"  ·  "+bar.Value.ToString("0")+"%";
                }
                processes=snapshot.Items.OrderByDescending(p=>p.Bytes).ThenBy(p=>p.Pid).ToList();
                info.Text=(snapshot.Total>0?"Доступно "+Size(snapshot.Available):"Объём памяти недоступен")+
                    "  ·  Процессов — "+processes.Count+"  ·  Не отвечают — "+processes.Count(p=>p.Hung)+
                    (snapshot.Partial?"  ·  Неполные данные":"");
                FilterProcesses();
            }
            catch(Exception)
            {
                if (!closed) info.Text="Не удалось прочитать данные. Нажмите «Обновить».";
            }
            finally
            {
                readingMemory=false;
                if (!closed && processes.Count==0) FilterProcesses();
                UpdateMaintenance();
            }
        }

        void FilterProcesses()
        {
            string q=Item<TextBox>("ProcessFilter").Text.Trim();
            bool hung=Item<CheckBox>("OnlyHung").IsChecked==true;
            var visible=processes.Where(p=>(!hung || p.Hung) && (q.Length==0 ||
                (p.Name??"").IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0 || p.Pid.ToString()==q)).ToList();
            ProcessList.SelectedItem=null;
            ProcessList.ItemsSource=visible;
            var empty=Item<TextBlock>("NoProcesses");
            empty.Text=readingMemory && processes.Count==0?"Загрузка…":"Совпадений нет";
            empty.Visibility=Show(visible.Count==0);
            ProcessSelection();
        }

        void ProcessSelection()
        {
            var entry=SelectedProcess;
            bool enabled=entry!=null && standardRights && !maintenanceBusy && !working && !readingMemory;
            Item<Button>("TrimMemory").IsEnabled=enabled && entry.CanTrim;
            Item<Button>("CloseProcess").IsEnabled=enabled && entry.CanClose;
            Item<TextBlock>("ProcessHint").Text=entry==null?"Выберите процесс из списка.":
                !String.IsNullOrWhiteSpace(entry.Reason)?entry.Reason:entry.Name+"  ·  PID "+entry.Pid;
        }

        async Task ChangeProcess(bool close)
        {
            var entry=SelectedProcess;
            if (entry==null || entry!=processTarget || closed || working || maintenanceBusy || confirming ||
                readingMemory || !OnMemory || !standardRights || !(close?entry.CanClose:entry.CanTrim)) return;
            string message;
            Result("MemoryResult","");
            Maintenance(true,close?"Отправляем запрос на закрытие…":"Освобождаем память выбранного процесса…");
            try
            {
                if (close && !services.ConfirmMaintenance(View,"Попросить «"+entry.Name+"» (PID "+entry.Pid+
                    ") закрыться?\n\nСохраните работу. Программа может показать запрос на сохранение или не ответить.")) return;
                if (closed || !OnMemory || entry!=SelectedProcess || entry!=processTarget) return;
                var outcome=await (close?services.CloseProcess(entry):services.Trim(entry));
                message=outcome.Message;
            }
            catch(Exception ex) {message="Операция не завершена. "+ex.GetBaseException().Message;}
            finally {Maintenance(false,"");}
            await RefreshMemory(message);
        }
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Media.Imaging;
using Sinh.App;
using Sinh.Core;
using Sinh.Settings;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

internal static class LinuxChecks
{
    private static int passed;
    private static string root = "";
    private static string Dir(string name) => Directory.CreateDirectory(Path.Combine(root,name)).FullName;

    [STAThread]
    public static int Main(string[] args)
    {
        if (!OperatingSystem.IsLinux()) return 1;
        if (args is ["--measure-group", var folder, var span]) return GroupMeasure.Run(folder, int.Parse(span));
        root = Directory.CreateTempSubdirectory("sithi-").FullName;
        try
        {
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Dir("config"));
            App.DataDirectory = Dir("state");
            App.SettingsStore = new(Path.Combine(App.DataDirectory,"settings.json"));
            App.SettingsStore.LoadAsync().GetAwaiter().GetResult();
            int exit = 1;
            App.TestStart = async window =>
            {
                try
                {
                    await CheckApp(window).WaitAsync(TimeSpan.FromSeconds(110));
                    Console.WriteLine($"Passed {passed} Linux checks");
                    exit = 0;
                }
                catch(Exception e)
                {
                    Console.Error.WriteLine(e);
                    Console.Error.WriteLine(window.Model.ErrorDetails ?? window.Model.Status);
                    foreach(var dialog in window.OwnedWindows)
                        Console.Error.WriteLine(dialog.Title + " " + string.Join(" ", Find<TextBlock>(dialog).Select(x=>x.Text)));
                }
                finally
                {
                    App.Exiting = true;
                    foreach(var dialog in window.OwnedWindows.ToArray()) dialog.Close();
                    window.Close();
                }
            };
            Sinh.App.Program.Build().StartWithClassicDesktopLifetime([]);
            return exit;
        }
        finally { Directory.Delete(root,true); }
    }

    private static void Check(bool success, string name)
    {
        if (!success) throw new InvalidOperationException(name);
        Console.WriteLine($"PASS {++passed} {name}");
    }
    private static IEnumerable<T> Find<T>(Window window) where T: Control =>
        window.GetVisualDescendants().OfType<T>().Where(t=>t.IsEffectivelyVisible);
    private static T Named<T>(Window window,string name) where T: Control =>
        Find<T>(window).Single(t=>(AutomationProperties.GetName(t)??"").Split('\n')[0]==name);
    private static void Click(Window window,string label)
    {
        var b = Named<Button>(window,label);
        if (!b.IsEffectivelyEnabled) throw new InvalidOperationException("Disabled " + label);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private static async Task Wait(Func<bool> done,string name)
    {
        var until=Environment.TickCount64+(name=="file watcher"?45000:15000);
        while(!done())
        {
            if(Environment.TickCount64>=until)throw new TimeoutException(name);
            await Task.Delay(50);
        }
        await Task.Delay(120);
    }
    private static async Task<Window> Modal(Window parent)
    {
        await Wait(()=>parent.OwnedWindows.Any(w=>w.IsVisible),"dialog");
        return parent.OwnedWindows.Single(w=>w.IsVisible);
    }
    private static async Task Capture(Window window,string name)
    {
        await Task.Delay(300);
        var dest=Environment.GetEnvironmentVariable("SITHI_SCREENSHOTS");
        if (string.IsNullOrEmpty(dest)) return;
        Directory.CreateDirectory(dest);
        using var bitmap=new RenderTargetBitmap(PixelSize.FromSize(window.Bounds.Size,1));
        bitmap.Render(window);
        bitmap.Save(Path.Combine(dest,name+".png"));
    }
    [DllImport("libc")] private static extern int mkfifo(string path,uint mode);

    private static async Task CheckApp(MainWindow window)
    {
        var model=window.Model;
        var store=model.Store;
        await Wait(()=>window.IsVisible&&window.Bounds.Width>0,"start");
        Check(!model.HasPairs && !store.Current.ShowSyncSummary && !store.Current.ShowPlanBeforeSync,"manual defaults");
        await Capture(window,"welcome");
        int reopened=0;
        App.TestStart=_=>reopened++;
        window.Hide();
        DesktopUi.ShowMain();
        await Task.Delay(250);
        Check(window.IsVisible && reopened==0,"restore does not repeat startup");
        Check(PathRules.Contains(root,LinuxDesktop.StartupFile),"isolated XDG");
        const string apphost = "/nix/store/test-sithi/lib/sithi/SITHI";
        const string wrapper = "/nix/store/test-sithi/bin/sithi";
        Check(LinuxDesktop.StartupExecutable(apphost,wrapper,"") == wrapper &&
            LinuxDesktop.StartupExecutable(apphost,"/tmp/other","") == apphost &&
            LinuxDesktop.StartupExecutable("/usr/lib64/sithi/SITHI",wrapper,"") == "/usr/lib64/sithi/SITHI",
            "Nix autostart keeps its library wrapper, Fedora uses the installed apphost");
        await LinuxDesktop.SetStartup(true);
        Check(File.ReadAllText(LinuxDesktop.StartupFile).Contains("--autostart"),"login desktop entry");
        await LinuxDesktop.SetStartup(false);
        Check(!File.Exists(LinuxDesktop.StartupFile),"disable login");
        for(int tap=0;tap<9;tap++) Click(window,"Разработчик MSS9LN");
        var signature=await Modal(window);
        Check(signature.Title?.Contains("MSS9LN")==true,"signature");
        signature.Close();
        var a=Dir("ПТО");var b=Dir("Копия");
        var source=Path.Combine(a,"Смета.xlsx");
        var target=Path.Combine(b,"Смета.xlsx");
        File.WriteAllText(source,"Сохранено");
        File.WriteAllText(Path.Combine(a,"~$Смета.xlsx"),"lock");
        File.CreateSymbolicLink(Path.Combine(a,"outside"),source);
        model.Add.Execute(null);
        var editor=await Modal(window);
        Named<TextBox>(editor,"Источник").Text=a;
        Named<TextBox>(editor,"Назначение").Text=b;
        Named<TextBox>(editor,"Название").Text="Проект · сметы";
        var calendar=Named<ComboBox>(editor,"Расписание");
        foreach(var i in new[]{1,2,3,4,0})
        {
            calendar.SelectedIndex=i;
            await Task.Delay(50);
            Check(Find<ComboBox>(editor).Any(c=>AutomationProperties.GetName(c)=="День недели")==(i==3),"schedule "+i);
        }
        await Capture(editor,"editor");
        Click(editor,"Сохранить пару");
        await Wait(()=>model.Pairs.Count==1&&!model.DialogOpen,"save pair");
        var row=model.Pairs.Single();
        Check(!File.Exists(target) && row.Pair.ApprovedRoots==null, "no automatic first write");
        Check(LinuxVolumes.Resolve(row.Pair with{UsbId=Guid.NewGuid()})==null && LinuxVolumes.ContextGuard(row.Pair)(),"different volume refused");
        var mounts=LinuxVolumes.Parse(["71 31 8:3 / /media/u/Foo\\040bar rw - vfat /dev/sdc1 rw"],new Dictionary<string,string>{{"/dev/sdc1","AA12-3456"}}).Single();
        Check(mounts.Portable && mounts.Root=="/media/u/Foo bar" && !new LinuxVolumes.Snapshot([mounts,mounts with {Number=72}]).ContainsKey(mounts.Id),"unique USB identity");
        var compare=model.RunPair!(row,false);
        var plan=await Modal(window);
        await Capture(plan,"plan");
        plan.Close();
        Check(await compare && !File.Exists(target) && row.Sizes.Length>0,"plan without writes");
        using(var file=new FileStream(source,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite))
            await model.RunSelectionAsync();
        Check(!model.HasError && !model.HasResult && File.ReadAllText(target)=="Сохранено" && Directory.GetFileSystemEntries(b).Length==1,"open document, lock file, symlink, tray-only");
        await Capture(window,"pairs");
        model.ToggleView.Execute(null);
        await Wait(()=>model.List.Mini,"mini");
        model.ToggleView.Execute(null);
        await Wait(()=>!model.List.Compact&&!model.List.Mini,"detailed");
        model.ToggleView.Execute(null);
        await Wait(()=>model.List.Compact&&!model.List.Mini,"compact");
        Check(model.Pairs.Single()==row && !model.Busy,"all three list modes preserve pair");
        var pair=row.Pair;
        Check((await window.Coordinator.LoadTransferAsync(pair.Id))?.Files.Count==1,"transfer list");
        File.WriteAllText(source,"Расчёт 2");
        await store.UpdateAsync(s=>s with {ShowSyncSummary=true});
        await model.RunSelectionAsync();
        Check(model.HasResult && File.ReadAllText(target)=="Расчёт 2","optional summary");
        await Capture(window,"summary");
        model.DismissResult();
        var history=new HistoryStore(App.DataDirectory);
        var entry=(await history.ListAsync(pair.Id)).Single();
        var historyDialog=DesktopUi.History(row.Pair,100_000_000);
        var versions=await Modal(window);
        await Capture(versions,"history");
        versions.Close();await historyDialog;
        File.WriteAllText(target,"Сохранено на носителе");
        var run=model.RunPair(row,true);
        var direction=await Modal(window);
        await Capture(direction,"direction");
        Click(direction,"Копировать из B · B → A");
        Check(await run && File.ReadAllText(source)=="Сохранено на носителе","reverse direction");
        var previous=HistoryTarget.Resolve(entry,row.Pair);
        await history.RestoreAsync(previous.Entry,[previous.Root],100_000_000,contextAvailable:previous.Available);
        Check(File.ReadAllText(target)=="Сохранено","restore history");
        model.Settings.Execute(null);
        var settings=await Modal(window);
        Click(settings,"О программе");
        await Wait(()=>Find<TextBlock>(settings).Any(t=>t.Text=="SITHI 1.0"),"About version");
        Check(App.DisplayVersion=="1.0","About shows SITHI 1.0");
        Click(settings,"О программе");
        Click(settings,"Пары папок");
        await Capture(settings,"settings");
        Click(settings,"Пары папок");
        Click(settings,"Внешний вид");
        await Task.Delay(200);
        Click(settings,"Светлая");
        await Wait(()=>!UI.Dark,"light theme");
        await Capture(settings,"appearance");
        Click(settings,"English");
        await Wait(()=>Localizer.Current.Language=="en","english");
        Check(!model.Busy && !model.BatchActive && settings.Title=="Settings","theme and language without scan");
        settings.Close();
        await Wait(()=>!model.DialogOpen,"settings closed");
        var backup=Path.Combine(root,"backup.json");
        await ConfigurationTransfer.ExportAsync(store.Current,backup);
        var imported=(await ConfigurationTransfer.ReadImportAsync(backup)).Pairs.Single();
        Check(imported.Paused && !imported.AutoOnConnect && LinuxVolumes.Resolve(imported)==null,"import cannot write");
        await Task.Run(CheckBatch);
        await CheckTransfer(window);
    }
    private static void CheckBatch()
    {
        static bool Reject(Action operation)
        {
            try { operation(); return false; }
            catch (IOException) { return true; }
        }
        var parent = Dir("copies");
        var paths = Enumerable.Range(0,12).Select(i => Dir($"job-{i}")).ToArray();
        var draft = new FolderPairDraft(new(),true,"Set",FolderSelection.Map(paths,parent,true),parent,true,
            UsbSide.Destination,Sinh.Settings.SyncMode.Updates,false,true,false,false,0,[]);
        var pairs = draft.Build([]);
        var first = pairs[0];
        Check(pairs.Length == 12 && pairs.All(p => LinuxVolumes.Resolve(p) == p && Directory.Exists(p.Destination)),
            "independent batch and mounted identities");
        PairBoundaries.ValidateBatch([first],pairs);
        var shared = pairs[1] with { Source=first.Source, SourceRelativePath=first.SourceRelativePath };
        PairBoundaries.ValidateBatch([first,shared],[]);
        Check(Reject(()=>PairBoundaries.ValidateBatch([first,shared with {Mode=Sinh.Settings.SyncMode.TwoWay}],[])),
            "two-way shared source rejected");
        Check(Reject(()=>PairBoundaries.ValidateBatch([first,pairs[1] with {Destination=first.Destination,UsbRelativePath=first.UsbRelativePath}],[])),
            "duplicate destination rejected");
        var missing = first with {UsbId=Guid.NewGuid()};
        PairBoundaries.ValidateBatch([pairs[1]],[missing]);
        Check(Reject(()=>PairBoundaries.ValidateBatch([pairs[1],missing],[])) &&
            Reject(()=>PairBoundaries.ValidateBatch([first with {Destination=pairs[1].Destination}],[])),
            "disconnected or redirected new destination rejected");
        var nested = Dir("job-0/child");
        var blocked = draft with {Roots=FolderSelection.Map([Dir("independent"),nested],parent,true)};
        Check(Reject(()=>blocked.Build([first with {Mode=Sinh.Settings.SyncMode.TwoWay}])) &&
            blocked.Roots.All(r=>!Directory.Exists(r.Destination)), "all boundaries checked before creating directories");
        var link = Path.Combine(parent,"link");
        Directory.CreateSymbolicLink(link,paths[3]);
        Check(Reject(()=>(draft with {Roots=FolderSelection.Map([Dir("link")],parent,true)}).Build([])),
            "batch symlink destination rejected");
    }
    private static async Task CheckTransfer(MainWindow window)
    {
        var model=window.Model;
        var a=Dir("Документы"); var b=Dir("Архив");
        var pair=new FolderPairDraft(new FolderPair(),true,"ПТО",FolderSelection.Map([a],b,false),b,false,
            UsbSide.Destination,Sinh.Settings.SyncMode.Mirror,true,true,false,false,0,["*.bak"]).Build([]).Single()
            with { IncludedExtensions=[".xlsx",".pdf"] };
        var bytes=new byte[30*1024];
        var random=new Random(1);
        for(int i=1;i<=300;i++)
        {
            random.NextBytes(bytes);
            await File.WriteAllBytesAsync(Path.Combine(a,$"Лист {i}.xlsx"),bytes);
        }
        var pipe=Path.Combine(a,"pipe");
        Check(mkfifo(pipe,384)==0,"test FIFO");
        var rejected=false;
        try { await Task.Run(()=>TreeScanner.ReadFileAsync(pipe,"pipe")).WaitAsync(TimeSpan.FromSeconds(4)); }
        catch(IOException){rejected=true;}
        Check(rejected,"special file cannot block scan");
        File.Delete(pipe);
        var pdf=new byte[2*1024*1024];random.NextBytes(pdf);
        await File.WriteAllBytesAsync(Path.Combine(a,"Копия.pdf"),pdf);
        File.WriteAllText(Path.Combine(b,"чужой.txt"),"keep");
        File.WriteAllText(Path.Combine(b,"старый.pdf"),"delete");
        await model.Store.UpdateAsync(s=>s with {Pairs=[pair],ShowSyncSummary=false,ArchiveSmallFiles=true});
        await Wait(()=>model.Pairs.Count==1 && model.Pairs[0].Pair.Id==pair.Id,"mirror profile");
        var row=model.Pairs[0];
        await model.RunSelectionAsync();
        Check(!model.HasError && !File.Exists(Path.Combine(b,"старый.pdf")) &&
            File.Exists(Path.Combine(b,"чужой.txt")) && Directory.GetFiles(b).Length==302,"mirror with type filter");
        Check(Directory.GetFiles(a).All(p=>SHA256.HashData(File.ReadAllBytes(p)).SequenceEqual(
            SHA256.HashData(File.ReadAllBytes(Path.Combine(b,Path.GetFileName(p)))))),"300 spreadsheets + 2 MiB PDF SHA256");
        var large=Path.Combine(a,"большой.pdf");
        await File.WriteAllBytesAsync(large,pdf);
        await model.Store.UpdateAsync(s=>s with {SpeedLimitMiB=1});
        var swapped=model.RunPair!(row,true);
        await Wait(()=>model.WritingFiles,"replace while copying");
        var clone=Path.Combine(a,"replace.tmp");
        File.Copy(large,clone);
        File.Move(clone,large,true);
        Check(!await swapped && model.HasError && !File.Exists(Path.Combine(b,Path.GetFileName(large))),"same-size timestamp-preserving source swap");

        var pending=model.RunPair!(row,true);
        await Wait(()=>model.WritingFiles,"copying");
        model.RequestStop();
        Check(!await pending && !File.Exists(Path.Combine(b,Path.GetFileName(large))),"cancel before commit");
        File.Delete(large);
        await model.Store.UpdateAsync(s=>s with {SpeedLimitMiB=0,Pairs=[s.Pairs[0] with {WatchChanges=true}]});
        await Wait(()=>row.Pair.WatchChanges && !model.Busy,"watchers");
        await Task.Delay(1500);
        await File.WriteAllTextAsync(Path.Combine(a,"новый.xlsx"),"new");
        await Wait(()=>File.Exists(Path.Combine(b,"новый.xlsx"))&&!model.Busy,"file watcher");
        Check(File.ReadAllText(Path.Combine(b,"новый.xlsx"))=="new","automatic saved document");
        await model.Store.UpdateAsync(s=>s with {Pairs=[s.Pairs[0] with {Paused=true}]});
        await Wait(()=>row.Pair.Paused,"pause");
        Check(!await model.RunPair(row,true),"paused pair");
    }
}

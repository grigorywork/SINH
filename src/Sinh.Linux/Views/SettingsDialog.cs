using Avalonia.Platform.Storage;
using Sinh.Core;
using Sinh.Settings;
using AppTheme = Sinh.Settings.Theme;

namespace Sinh.App;

internal sealed class SettingsDialog : Dialog
{
    private readonly SettingsStore store;
    private readonly Func<bool> canEdit;
    private TextBlock status=null!;
    private bool pending;
    internal SettingsDialog(SettingsStore store,Func<bool> canEdit):base("Настройки",720,640)
    {
        this.store=store;this.canEdit=canEdit;
        Build();
        Closing+=(_,args)=>{if(pending)args.Cancel=true;};
    }

    private void Build(bool appearance=false)
    {
        ApplyFrame();
        status=Text("",14,Muted,false,true);
        var sections=Stack(12,
            Section("Внешний вид",MaterialIconKind.PaletteOutline,AppearancePanel,appearance),
            Section("Пары папок",MaterialIconKind.FolderMultipleOutline,Pairs),
            Section("История и восстановление",MaterialIconKind.History,History),
            Section("Дополнительно",MaterialIconKind.Tune,General),
            Section("О программе",MaterialIconKind.InformationOutline,()=>Row(12,new Image{Source=App.Logo,Width=34,Height=34},Text("SITHI "+App.DisplayVersion,16),Signature.Button(this))));
        var done=Btn("Готово",MaterialIconKind.Check,Close,true);
        var footer=GridOf("*,Auto",status,done);
        footer.Margin=new(0,14,0,0);
        Body.Child=Lines("*,Auto",Scroll(sections),footer);
    }

    private async Task Change(Func<AppSettings,AppSettings> update,bool theme=false)
    {
        try
        {
            await store.UpdateAsync(update);
            if(theme && IsVisible)
            {
                ((App)Application.Current!).ApplyStyle(store.Current.Appearance);
                Build(true);
            }
            status.Text=T("Сохранено");
        }
        catch(Exception ex){status.Text=Localizer.Error(ex);}
    }

    private Control AppearancePanel()
    {
        var a=store.Current.Appearance;
        Task Set(Func<Appearance,Appearance> update)=>Change(s=>s with {Appearance=update(s.Appearance)},true);
        var preset=Btn("Стиль SITHI",MaterialIconKind.PaletteOutline);
        OnClick(preset,()=>Set(x=>x.WithSithiStyle()));
        Control Options<TValue>(string label,TValue current,(string Title,TValue Value)[] items,Func<Appearance,TValue,Appearance> set)
        {
            var buttons=items.Select(pair=>
            {
                var choice=Btn(pair.Title,primary:EqualityComparer<TValue>.Default.Equals(current,pair.Value));
                choice.Padding=new(10,6);choice.CornerRadius=new(15);
                OnClick(choice,()=>Set(x=>set(x,pair.Value)));
                return choice;
            }).ToArray();
            return Labelled(label,Wrap(buttons));
        }
        var fonts=new List<(string Title,string Id)> { (T("Системный"),"System") };
        fonts.AddRange(UI.Fonts.Select(f=>(f.Value,"builtin:"+f.Key)));
        fonts.AddRange(new[]{("Sans","system:sans"),("Serif","system:serif"),("Mono","system:mono"),("Cursive","system:hand")});
        fonts.AddRange(FontManager.Current.SystemFonts.Select(f=>(f.Name,f.Name)).OrderBy(f=>f.Item1));
        var font=Choice(fonts.Select(x=>x.Title),Math.Max(0,fonts.FindIndex(x=>x.Id==a.Font)),"Шрифт");
        font.SelectionChanged+=async (_,_)=>{if(font.SelectedIndex>=0){var id=fonts[font.SelectedIndex].Id; await Set(x=>x with {Font=id});}};
        var glass=Btn("Редактор стекла…",MaterialIconKind.Tune);
        OnClick(glass,async ()=>
        {
            var updated=await GlassDialog.Edit(this,a);
            if(updated!=null) await Set(_=>updated);
        });
        return Stack(9,preset,
            Options("Язык",a.Language,[("Русский","ru"),("English","en")],(x,v)=>x with{Language=v}),
            Options("Тема",a.Theme,[("Системная",AppTheme.System),("Светлая",AppTheme.Light),("Тёмная",AppTheme.Dark),("Графит",AppTheme.Graphite),("Тёплый свет",AppTheme.WarmLight)],(x,v)=>x with{Theme=v}),
            Options("Стиль",a.Glass,[("Классика",false),("Матовое стекло",true)],(x,v)=>x with{Glass=v}),
            Options("Размер шрифта",a.Scale,[("Компактный",.85),("Обычный",1d),("Крупный",1.15)],(x,v)=>x with {Scale=v}),
            Options("Акцент",a.Accent,[("По теме","Theme"),("Системный","System"),("Фиолетовый","Purple"),("Синий","Blue"),("Зелёный","Green"),("Оранжевый","Orange"),("Розовый","Pink"),("Бирюзовый","Teal")],(x,v)=>x with {Accent=v}),
            Labelled("Шрифт",font),glass);
    }

    private ComboBox Picker()
    {
        var picker=Choice([], -1,"Пары папок");
        picker.ItemsSource=store.Current.Pairs;
        picker.ItemTemplate=new Avalonia.Controls.Templates.FuncDataTemplate<FolderPair>((pair,_)=>Text(pair.Name,15));
        picker.SelectedIndex=store.Current.Pairs.Count>0?0:-1;
        picker.DropDownOpened+=(_,_)=>Refresh(picker);
        return picker;
    }
    private void Refresh(ComboBox picker)
    {
        if(ReferenceEquals(picker.ItemsSource,store.Current.Pairs))return;
        var id=(picker.SelectedItem as FolderPair)?.Id;
        picker.ItemsSource=store.Current.Pairs;
        picker.SelectedItem=store.Current.Pairs.FirstOrDefault(p=>p.Id==id)??store.Current.Pairs.FirstOrDefault();
    }
    private void Guard()
    {
        if(!canEdit()) throw new IOException(T("Дождитесь завершения синхронизации."));
    }
    private Control Pairs()
    {
        var picker=Picker();
        var add=Btn("Добавить",MaterialIconKind.FolderPlusOutline);
        var edit=Btn("Изменить",MaterialIconKind.PencilOutline);
        var remove=Btn("Удалить пару",MaterialIconKind.DeleteOutline);
        var more=Btn("Действия для всех пар",MaterialIconKind.DotsHorizontal,glyph:true);
        OnClick(add,async ()=>{Guard();await DesktopUi.Edit(this,store,null);Refresh(picker);});
        OnClick(edit,async ()=>{Guard();if(picker.SelectedItem is FolderPair p) await DesktopUi.Edit(this,store,p);Refresh(picker);});
        OnClick(remove,async ()=>{Guard();if(picker.SelectedItem is FolderPair p)await DesktopUi.Remove(this,store,p);Refresh(picker);});
        more.Click+=(_,_) =>
        {
            var menu=new ContextMenu();
            foreach(var value in new[]{true,false})
                menu.Items.Add(new MenuItem {Header=T(value?"Включить запуск при подключении USB для всех пар":"Выключить запуск при подключении USB для всех пар"),Command=new AsyncCommand(async ()=>
                {
                    Guard();
                    var ids=value ? await Task.Run(()=>SafeEject.ConnectedTargets(store.Current.Pairs).Select(m=>m.Id).ToHashSet()):[];
                    var affected=0;
                    await store.UpdateAsync(s=>s with {Pairs=s.Pairs.Select(p=>
                    {
                        if (p.AutoOnConnect==value || value && (SafeEject.VolumeOf(p) is not {} id || !ids.Contains(id))) return p;
                        affected++;return p with {AutoOnConnect=value};
                    }).ToArray()});
                    status.Text=Format(value?"BulkUsbEnabled":"BulkUsbDisabled",affected);Refresh(picker);
                })});
            menu.Open(more);
        };
        return Stack(16,picker,Wrap(Row(10,add,edit),Row(10,remove,more)));
    }
    private Control Number(string title,int value,int low,int high,Func<AppSettings,int,AppSettings> update)
    {
        var number=new NumericUpDown{Minimum=low,Maximum=high,Value=value,Increment=1,FormatString="0",MinHeight=42};
        number.ValueChanged+=async (_,e)=>{if(e.NewValue is decimal v && v>=low && v<=high) await Change(s=>update(s,(int)v));};
        return Labelled(title,number);
    }
    private Control History()
    {
        var picker=Picker();
        var show=Btn("История и восстановление",MaterialIconKind.History);
        OnClick(show,async ()=>{Guard();if(picker.SelectedItem is FolderPair p) await DesktopUi.History(p,store.Current.HistoryLimitMiB*1048576,owner:this);});
        var usage=Text("",14,Muted);
        async Task ReadUsage()
        {
            try
            {
                var cap=await Task.Run(()=>new HistoryStore(App.DataDirectory).GetCapacity(store.Current.HistoryLimitMiB*1048576));
                usage.Text=Format("HistoryUsage",FileSize(cap.UsedBytes),FileSize(cap.LimitBytes));
                usage.Foreground=cap.NearLimit?Warn:Muted;
            }
            catch(Exception e){usage.Text=Localizer.Error(e);}
        }
        _=ReadUsage();
        return Stack(12,picker,show,usage,
            Number(L("Лимит истории, МиБ","History limit, MiB"),(int)store.Current.HistoryLimitMiB,16,1048576,(s,v)=>s with{HistoryLimitMiB=v}),
            Number(L("Хранить дней · 0 без ограничения","Keep days · 0 unlimited"),store.Current.HistoryRetentionDays,0,3650,(s,v)=>s with{HistoryRetentionDays=v}));
    }

    private Control General()
    {
        var a=store.Current;
        Control Flag(string name,bool value,Func<AppSettings,bool,AppSettings> update)
        {
            var check=Check(name,value);
            check.Click+=async (_,_)=>{var next=check.IsChecked==true;await Change(s=>update(s,next));};
            return check;
        }
        var startup=Check(L("Автозапуск при входе","Start at login"),a.AutoStart);
        startup.Click+=async (_,_) =>
        {
            pending=true;
            var value=startup.IsChecked==true;
            try
            {
                await LinuxDesktop.SetStartup(value);
                await store.UpdateAsync(s=>s with{AutoStart=value});
            }
            catch(Exception ex){ startup.IsChecked=store.Current.AutoStart;status.Text=ex.Message; }
            finally{pending=false;}
        };
        var days=new[]{0,1,3,7,10,30};
        var backups=Choice(days.Select(d=>d==0?L("Выключено","Off"):d+L(" дн."," days")),Array.IndexOf(days,a.ConfigurationBackupDays),"Копия настроек");
        backups.SelectionChanged+=async (_,_)=>{if(backups.SelectedIndex>=0){int n=days[backups.SelectedIndex];await Change(s=>s with{ConfigurationBackupDays=n});}};
        var save=Btn("Создать копию настроек",MaterialIconKind.ContentSaveOutline);
        OnClick(save,async ()=>{await ConfigurationBackups.SaveAsync(store.Current);status.Text=T("Сохранено");});
        var export=Btn(L("Экспорт","Export"),MaterialIconKind.Export);
        OnClick(export,async ()=>
        {
            var file=await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions {SuggestedFileName="SITHI.json",DefaultExtension="json",ShowOverwritePrompt=true});
            if(file?.TryGetLocalPath() is {} path) { await ConfigurationTransfer.ExportAsync(store.Current,path); status.Text=T("Сохранено"); }
        });
        var import=Btn(L("Импорт","Import"),MaterialIconKind.Import);
        OnClick(import,async ()=>
        {
            Guard();
            var files=await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{AllowMultiple=false});
            if(files.FirstOrDefault()?.TryGetLocalPath() is not {} path)return;
            var imported=await ConfigurationTransfer.ReadImportAsync(path);
            if(!await DesktopUi.Message(this,L("Импорт","Import"),Format("ImportSummary",imported.Pairs.Count,imported.Pairs.Count)+
                L("\nОткройте каждую пару и заново подтвердите пути Linux.","\nEdit each pair to confirm Linux paths."),L("Импорт","Import")))return;
            Guard();
            await ConfigurationBackups.SaveAsync(store.Current);
            await store.UpdateAsync(_=>imported);
            await LinuxDesktop.SetStartup(false);
            ((App)Application.Current!).ApplyStyle(store.Current.Appearance);
            Build();
        });
        return Stack(9,startup,Flag("Старт свёрнутым",a.StartMinimized,(s,v)=>s with{StartMinimized=v}),
            Flag("Оставлять в трее",a.CloseBehavior==CloseBehavior.Tray,(s,v)=>s with{CloseBehavior=v?CloseBehavior.Tray:CloseBehavior.Exit}),
            Flag("Уведомлять об успехе",a.NotifySuccess,(s,v)=>s with{NotifySuccess=v}),
            Flag("Уведомления об ошибках",a.NotifyError,(s,v)=>s with{NotifyError=v}),
            Flag("Уведомления о конфликтах",a.NotifyConflict,(s,v)=>s with{NotifyConflict=v}),
            Flag("Экран итогов",a.ShowSyncSummary,(s,v)=>s with{ShowSyncSummary=v}),
            Flag("Показывать план при ручной синхронизации",a.ShowPlanBeforeSync,(s,v)=>s with{ShowPlanBeforeSync=v}),
            Flag("Упаковывать наборы мелких файлов (до 1 МиБ каждый)",a.ArchiveSmallFiles,(s,v)=>s with{ArchiveSmallFiles=v}),
            Number("Упаковка: минимум файлов",a.ArchiveMinimumFiles,1,1000000,(s,v)=>s with{ArchiveMinimumFiles=v}),
            Number("Упаковка: минимум всего, МиБ",a.ArchiveMinimumMiB,1,1048576,(s,v)=>s with{ArchiveMinimumMiB=v}),
            Number("Лимит скорости, МиБ/с · 0 без ограничения",a.SpeedLimitMiB,0,10240,(s,v)=>s with{SpeedLimitMiB=v}),
            Number("Контрольная сверка, мин",a.ScanMinutes,1,1440,(s,v)=>s with{ScanMinutes=v}),
            Number("Журнал, дней",a.LogDays,1,3650,(s,v)=>s with{LogDays=v}),
            Labelled("Копия настроек",backups),Wrap(save,export,import));
    }
}

internal static class GlassDialog
{
    internal static async Task<Appearance?> Edit(Window owner,Appearance original)
    {
        var d=new Dialog(L("Редактор стекла","Glass editor"),570,620);
        var tintKeys=new[]{"Theme","Blue","Teal","Lilac","Pink","Amber","Green","Graphite"};
        var backgroundKeys=new[]{"Aurora","Stripes","Solid"};
        var opacity=new Slider{Minimum=0,Maximum=100,Value=original.Transparency};
        var frost=new Slider{Minimum=0,Maximum=100,Value=original.Frost};
        var tint=Choice(new[]{"По теме","Голубой","Бирюзовый","Сиреневый","Розовый","Янтарный","Зелёный","Графитовый"}.Select(T),Math.Max(0,Array.IndexOf(tintKeys,original.Tint)),"Оттенок");
        var background=Choice(new[]{"Аврора","Полосы","Однотонный"}.Select(T),Math.Max(0,Array.IndexOf(backgroundKeys,original.Background)),"Рисунок");
        Appearance Draft()=>original with {Glass=true,Transparency=opacity.Value,Frost=frost.Value,Tint=tintKeys[tint.SelectedIndex],Background=backgroundKeys[background.SelectedIndex]};
        var sample=Card(Text("SITHI",21,Ink,true)); sample.Height=80;
        void Preview()=>sample.Background=Shell.GlassBrush(Draft());
        opacity.ValueChanged+=(_,_)=>Preview();frost.ValueChanged+=(_,_)=>Preview();
        tint.SelectionChanged+=(_,_)=>Preview();background.SelectionChanged+=(_,_)=>Preview();Preview();
        var reset=Btn("Сбросить",click:()=>{opacity.Value=50;frost.Value=0;tint.SelectedIndex=background.SelectedIndex=0;});
        d.Fill(Scroll(Stack(10,sample,Labelled("Прозрачность, %",opacity),Labelled("Матовость поверхности, %",frost),Labelled("Оттенок",tint),Labelled("Рисунок",background))),
            reset,d.Cancel(),Btn("Сохранить",MaterialIconKind.Check,()=>d.Close(Draft()),true));
        return await d.ShowDialog<Appearance?>(owner);
    }
}

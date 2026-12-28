using Avalonia.Platform.Storage;
using System.Globalization;
using Sinh.Core;
using SyncMode = Sinh.Settings.SyncMode;
using Sinh.Settings;

namespace Sinh.App;

internal sealed class EditorDialog : Dialog
{
    internal EditorDialog(SettingsStore store,FolderPair? original) :
        base(original==null?L("Новая пара","New pair"):L("Изменить пару","Edit pair"),720,680)
    {
        var pair=original??new FolderPair();
        var name=EntryBox(pair.Name,"Название");
        var source=EntryBox(pair.Source,"Источник");
        var target=EntryBox(pair.Destination,"Назначение");
        var multi=Stack(3);
        var chosen=new Dictionary<string,CheckBox>();
        var usbSide=Choice(new[]{T("USB в назначении"),T("USB в источнике")},(int)pair.UsbSide,"USB");
        var swap=Btn("Поменять местами",MaterialIconKind.SwapHorizontal,flat:true);
        var sourceGlyph=new ContentControl();
        var targetGlyph=new ContentControl();
        void Refresh()
        {
            sourceGlyph.Content=Device(usbSide.SelectedIndex==1,21);
            targetGlyph.Content=Device(usbSide.SelectedIndex!=1,21);
            swap.IsEnabled=chosen.Count==0;
            source.IsVisible=chosen.Count==0;
        }
        swap.Click+=(_,_)=>{(source.Text,target.Text)=(target.Text,source.Text);usbSide.SelectedIndex=1-usbSide.SelectedIndex;};
        usbSide.SelectionChanged+=(_,_)=>Refresh();
        var body=Stack(12,GridOf("*,Auto",Text(T("Папки для синхронизации"),22,Ink,true,true),swap));
        Control Field(TextBox input,bool from)
        {
            input.BorderThickness=new(0); input.Background=Brushes.Transparent;
            var browse=Btn(from?"Добавить папки…":"Выбрать назначение…",from?MaterialIconKind.FolderPlusOutline:MaterialIconKind.FolderOpenOutline,glyph:true,flat:true);
            var preview=Text("",15);
            preview.IsHitTestVisible=false;preview.Margin=new(12,0);
            void HintPath()
            {
                var value=input.Text??"";
                ToolTip.SetTip(input,value);
                var compact=PairViewModel.CompactPath(value);
                preview.Text=compact;
                preview.IsVisible=input.IsVisible && !input.IsKeyboardFocusWithin && value.Length>56 && compact!=value;
                input.Opacity=preview.IsVisible?0:1;
            }
            input.TextChanged+=(_,_)=>HintPath();
            input.GotFocus+=(_,_)=>HintPath();
            input.LostFocus+=(_,_)=>HintPath();
            HintPath();
            OnClick(browse,async ()=>
            {
                var result=await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                    {AllowMultiple=from && original==null,Title=T("Выберите папки")});
                if(result.Count==0)return;
                var paths=result.Select(p=>p.TryGetLocalPath()??throw new IOException(L("Сначала смонтируйте папку.","Mount the folder first."))).ToArray();
                if(!from || original!=null) input.Text=paths[0];
                else
                {
                    var existing=chosen.Count>0?chosen.Keys.AsEnumerable():string.IsNullOrWhiteSpace(input.Text)?[]:[input.Text];
                    var all=FolderSelection.Accumulate(existing,paths);
                    if(all.Count==1) input.Text=all[0];
                    else
                    {
                        foreach(var path in all)
                        {
                            if(chosen.ContainsKey(path)) continue;
                            var option=Check(path,true);
                            chosen.Add(path,option);multi.Children.Add(option);
                        }
                        input.Text="";
                        name.IsEnabled=false;
                    }
                }
                Refresh();
            });
            var box=new Grid();box.Children.Add(input);box.Children.Add(preview);
            var container=Card(GridOf("32,*,46",from?sourceGlyph:targetGlyph,box,browse),1);
            container.Background=FieldFill;container.Padding=new(8,0,1,0);
            return container;
        }
        body.Children.Add(multi);
        body.Children.Add(Labelled("Источник",Field(source,true)));
        body.Children.Add(Labelled("Назначение",Field(target,false)));
        Refresh();
        var modes=Choice(new[]{"Обновления","Зеркало A → B","Двусторонний обмен"}.Select(T),(int)pair.Mode,"Режим");
        var kind=Choice(new[]{"Без расписания","Каждый день","Через день","Раз в неделю","Через заданный интервал"}.Select(T),
            pair.Calendar!=null?(int)pair.Calendar.Frequency+1:pair.IntervalMinutes>0?4:0,"Расписание");
        body.Children.Add(GridOf("*,14,*",Labelled("Режим",modes),new Border(),Labelled("Расписание",kind)));
        var when=EntryBox(pair.Calendar?.Time.ToString("HH:mm",CultureInfo.InvariantCulture)??"09:00","Местное время (чч:мм)");
        var days=new[]{DayOfWeek.Monday,DayOfWeek.Tuesday,DayOfWeek.Wednesday,DayOfWeek.Thursday,DayOfWeek.Friday,DayOfWeek.Saturday,DayOfWeek.Sunday};
        var week=Choice(days.Select(CultureInfo.CurrentCulture.DateTimeFormat.GetDayName),Array.IndexOf(days,pair.Calendar?.FirstDay.DayOfWeek??DayOfWeek.Monday),"День недели");
        var interval=EntryBox(Math.Max(1,pair.IntervalMinutes).ToString(),"Интервал, мин · 0 — выключено");
        var clock=Labelled("Местное время (чч:мм)",when);
        var weekday=Labelled("День недели",week);
        var minutes=Labelled(L("Интервал, мин","Interval, min"),interval);
        body.Children.Add(clock);body.Children.Add(weekday);body.Children.Add(minutes);
        var connect=Check("При подключении USB",pair.AutoOnConnect);
        var deletes=Check("Переносить удаления",pair.AllowDeletes);
        var history=Check("История файлов",pair.History);
        var watch=Check("При изменении файлов",pair.WatchChanges);
        void Schedule()
        {
            var calendar=kind.SelectedIndex is >=1 and <=3;
            clock.IsVisible=calendar;weekday.IsVisible=kind.SelectedIndex==3;minutes.IsVisible=kind.SelectedIndex==4;
            if(calendar)watch.IsChecked=false;
            watch.IsEnabled=!calendar;
        }
        Schedule(); kind.SelectionChanged+=(_,_)=>Schedule();
        body.Children.Add(Wrap(connect,deletes));
        body.Children.Add(Labelled("Название",name));
        var patterns=EntryBox(string.Join("\n",pair.Exclusions),"Исключения · по одному шаблону на строку");
        patterns.AcceptsReturn=true;patterns.MinHeight=86;patterns.MaxHeight=160;
        var extra=Stack(10,usbSide,Wrap(history,watch),Labelled("Исключения · по одному шаблону на строку",patterns));
        var more=UI.Section("Ещё",MaterialIconKind.DotsHorizontal,()=>extra,pair.WatchChanges||!pair.History||pair.AutoOnConnect||pair.Exclusions.Count>0);
        connect.IsCheckedChanged+=(_,_)=>{if(connect.IsChecked==true){more.IsExpanded=true;Dispatcher.UIThread.Post(()=>usbSide.BringIntoView());}};
        body.Children.Add(more);
        var save=Btn("Сохранить пару",MaterialIconKind.Check,primary:true);
        Fill(Scroll(body),Cancel(),save);
        Save(save,async ()=>
        {
            var paths=chosen.Count>0?chosen.Where(c=>c.Value.IsChecked==true).Select(c=>c.Key).ToArray():[source.Text??""];
            var dest=target.Text??"";
            if(paths.Length==0 || paths.Any(string.IsNullOrWhiteSpace) || string.IsNullOrWhiteSpace(dest) || string.IsNullOrWhiteSpace(name.Text))
                throw new IOException(T("Заполните название и оба пути."));
            var step=0;
            if(kind.SelectedIndex==4 && (!int.TryParse(interval.Text,out step) || step is <1 or >10080))
                throw new IOException(L("Интервал от 1 до 10 080 мин.","Interval must be 1–10,080 min."));
            CalendarSyncSchedule? schedule=null;
            if(kind.SelectedIndex is >=1 and <=3)
            {
                if(!TimeOnly.TryParseExact(when.Text,["HH:mm","H:mm"],CultureInfo.InvariantCulture,DateTimeStyles.None,out var time))
                    throw new IOException(T("Укажите местное время в формате чч:мм."));
                var frequency=(CalendarFrequency)(kind.SelectedIndex-1);
                var day=days[week.SelectedIndex];
                schedule=pair.Calendar is {} old && old.Time==time && old.Frequency==frequency &&
                    (frequency!=CalendarFrequency.Weekly||old.FirstDay.DayOfWeek==day)?old:
                    CalendarSyncSchedule.Create(frequency,time,day,DateTimeOffset.Now,TimeZoneInfo.Local);
            }
            var grouped=chosen.Count>0;
            var mode=(SyncMode)modes.SelectedIndex;
            var side=(UsbSide)usbSide.SelectedIndex;
            var allow=deletes.IsChecked==true;var keep=history.IsChecked==true;var auto=connect.IsChecked==true;var changes=watch.IsChecked==true;
            var excluded=(patterns.Text??"").Split(['\n','\r'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
            var title=name.Text.Trim();
            if(original==null && title=="Новая пара")title=Path.GetFileName(Path.TrimEndingDirectorySeparator(paths[0]));
            var results=await Task.Run(()=>
            {
                LinuxVolumes.ValidatePath(dest);
                foreach(var path in paths) LinuxVolumes.ValidatePath(path);
                var roots=FolderSelection.Map(paths,dest,grouped);
                var template=excluded.SequenceEqual(pair.Exclusions)?pair:pair with {ApprovedRoots=null};
                return new FolderPairDraft(template,original==null,title,roots,Path.GetFullPath(dest),grouped,side,mode,allow,keep,auto,changes,step,excluded,schedule).Build(store.Current.Pairs);
            });
            await store.UpdateAsync(s=>
            {
                foreach(var result in results)
                {
                    var resolved=LinuxVolumes.Resolve(result)??throw new IOException(T("Настроенный носитель отключён."));
                    PairBoundaries.Validate(resolved,s.Pairs.Concat(results));
                }
                return s with {Pairs=original==null ? [..s.Pairs,..results] :
                    s.Pairs.Select(p=>p.Id==original.Id?results[0] with {Paused=p.Paused}:p).ToArray()};
            });
        });
    }
}

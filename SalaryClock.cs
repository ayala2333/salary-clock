using System;
using System.Drawing;
using System.Windows.Forms;
using System.Globalization;
using System.IO;
using System.Xml.Serialization;

using System.Reflection;
using System.Runtime.InteropServices;
using W = System.Windows;
using UI = System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using ScaleTransform = System.Windows.Media.ScaleTransform;
using Media = System.Windows.Media;
using System.Windows.Threading;

public class Settings {
 public string InterfaceFont="Microsoft YaHei UI", AmountFont="Microsoft YaHei UI";
 public Settings Copy(){return (Settings)MemberwiseClone();}
 public decimal Salary=10000;
 public int Start=540, End=1080, Lunch=720, Resume=780;
 public bool Break=true, Pin=true;
 public bool PrivacyMode=false;
 public DateTime MoodDate;
 public string MoodText="";
 public string MoodOn(DateTime day){return MoodDate.Date==day.Date ? (MoodText ?? "") : "";}
 public int Days=31;
 public const int MistBlue=0x253444, WarmWhite=0xF6F2EB, Apricot=0xFFD19B;
 public int BackgroundTransparency=100, BackgroundRgb=MistBlue, TodayRgb=Apricot, TextRgb=WarmWhite;
 public bool Works(DateTime d){return (Days & (1<<(((int)d.DayOfWeek+6)%7)))!=0;}
 public double Hours(DateTime d){
  if(!Works(d)) return 0;
  double t=d.TimeOfDay.TotalMinutes;
  return Math.Max(0,Math.Min(t,End)-Start)-(Break?Math.Max(0,Math.Min(t,Resume)-Lunch):0);
 }
 public int Minutes {get{return End-Start-(Break?Resume-Lunch:0);}}
 public bool Valid(){return Salary>0 && Salary<=100000000 && Days>0 && Days<=127 && Start>=0 && End<1440 && Start<End && (!Break || (Start<=Lunch && Lunch<Resume && Resume<=End && Minutes>0));}
}
class Wallet : System.Windows.Forms.IWin32Window {
 sealed class Palette {
  public readonly string Name, Caption;
  public readonly int Transparency, Background, Text, Accent;
  public Palette(string name,string caption,int transparency,int background,int text,int accent){
   Name=name; Caption=caption; Transparency=transparency; Background=background; Text=text; Accent=accent;
  }
 }
 static readonly Palette[] palettes = {
  new Palette("透明背景","透明背景",100,Settings.MistBlue,Settings.WarmWhite,Settings.Apricot),
  new Palette("Light Modern","明亮模式",0,0xFFFFFF,0x3B3B3B,0x005FB8),
  new Palette("Dark Modern","夜间模式",0,0x1F1F1F,0xCCCCCC,0x85B6FF)
 };
 static readonly string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SalaryClock","settings.xml");
 static readonly XmlSerializer xml=new XmlSerializer(typeof(Settings));
 readonly W.Window window;
 readonly UI.TextBlock today, month, status, detail;
 readonly ScaleTransform progressFill;
 readonly UI.Button pin, mood;
 string displayedMood;
 readonly DispatcherTimer tick = new DispatcherTimer();
 readonly DispatcherTimer hoverTimer = new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(50)};
 readonly UI.Grid surface;
 bool movingOrSizing;
 Settings s = new Settings();
 public IntPtr Handle { get { return new WindowInteropHelper(window).Handle; } }

 [DllImport("user32.dll")]
 static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);
 [DllImport("user32.dll")]
 static extern IntPtr WindowFromPoint(Point point);

 T Element<T>(string name) where T : W.FrameworkElement {
  return (T)window.FindName(name);
 }

 public Wallet(){
  bool fresh=true;
  try{using(var f=File.OpenRead(path)){var c=(Settings)xml.Deserialize(f);if(c.Valid()){s=c;fresh=false;}}}catch(Exception){}
  if(s.BackgroundTransparency==100 && s.BackgroundRgb==0x181F23 && s.TextRgb==0xFFFFFF && s.TodayRgb==0x98F2D4){
   s.BackgroundRgb=Settings.MistBlue;
   s.TextRgb=Settings.WarmWhite;
   s.TodayRgb=Settings.Apricot;
  }
  using (var layout = Assembly.GetExecutingAssembly().GetManifestResourceStream("Wallet.xaml"))
   window = (W.Window)XamlReader.Load(layout);
  surface = Element<UI.Grid>("Surface");
  today = Element<UI.TextBlock>("Today");
  month = Element<UI.TextBlock>("Month");
  detail = Element<UI.TextBlock>("Detail");
  status = Element<UI.TextBlock>("Status");
  progressFill = (ScaleTransform)Element<UI.Border>("Progress").RenderTransform;
  pin = Element<UI.Button>("Pin");
  mood = Element<UI.Button>("Mood");
  mood.Loaded+=(a,b)=>SetupMoodScroll();
  mood.Click += (a,b) => EditMood();
  UpdatePin();
  pin.Click += (a,b) => { s.Pin = !s.Pin; UpdatePin(); Save(); };
  Element<UI.Button>("SettingsButton").Click += (a,b) => Edit();
  Element<UI.Button>("MinimizeButton").Click += (a,b) => window.WindowState = W.WindowState.Minimized;
  Element<UI.Button>("CloseButton").Click += (a,b) => window.Close();
  Element<UI.Border>("Grip").MouseLeftButtonDown += (a,b) => {
   b.Handled = true;
   // Start the native bottom-right sizing loop (WM_SYSCOMMAND, SC_SIZE + WMSZ_BOTTOMRIGHT).
   SendMessage(Handle, 0x0112, new IntPtr(0xF008), IntPtr.Zero);
  };
  ApplyAppearance();
  hoverTimer.Tick += (a,b) => UpdateHoverVisibility();
  ApplyPrivacyMode();
  window.SourceInitialized += (a,b) => HwndSource.FromHwnd(Handle).AddHook(WindowHitTest);
  tick.Interval = TimeSpan.FromMilliseconds(500);
  tick.Tick += (a,b) => RefreshPay();
  window.Closed += (a,b) => { tick.Stop(); hoverTimer.Stop(); };
  RefreshPay();
  tick.Start();
  if(fresh)window.ContentRendered += FirstRunSettings;
 }

 IntPtr WindowHitTest(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled){
  if(message == 0x0231 || message == 0x0232){ // WM_ENTERSIZEMOVE / WM_EXITSIZEMOVE
   movingOrSizing = message == 0x0231;
   if(s.PrivacyMode) UpdateHoverVisibility();
  }
  if(message != 0x0084) return IntPtr.Zero; // WM_NCHITTEST
  long packed = lParam.ToInt64();
  var screenPoint = new W.Point(unchecked((short)packed), unchecked((short)(packed >> 16)));
  var hit = Media.VisualTreeHelper.HitTest(window, window.PointFromScreen(screenPoint));
  if(hit == null) return IntPtr.Zero;
  var grip = Element<UI.Border>("Grip");
  for(var item = hit.VisualHit; item != null; item = Media.VisualTreeHelper.GetParent(item)){
   if(item is UI.Button || item == grip) return IntPtr.Zero;
  }
  handled = true;
  return new IntPtr(2); // HTCAPTION lets Windows drag the floating surface.
 }

 void ApplyPrivacyMode(){
  // Keep a hit-testable surface at the original position while the content is hidden.
  window.Background = s.PrivacyMode ? new Media.SolidColorBrush(Media.Color.FromArgb(1,0,0,0)) : Media.Brushes.Transparent;
  hoverTimer.IsEnabled = s.PrivacyMode;
  UpdateHoverVisibility();
 }

 void UpdateHoverVisibility(){
  bool show = !s.PrivacyMode || (window.IsVisible && window.WindowState != W.WindowState.Minimized &&
   (movingOrSizing || WindowFromPoint(Cursor.Position) == Handle));
  surface.Visibility = show ? W.Visibility.Visible : W.Visibility.Hidden;
 }

 static Media.SolidColorBrush TextBrush(int rgb){
  var c = Color.FromArgb(rgb);
  return new Media.SolidColorBrush(Media.Color.FromRgb(c.R,c.G,c.B));
 }

 void ApplyAppearance(){
  window.FontFamily=ResolveFont(s.InterfaceFont);
  today.FontFamily=month.FontFamily=ResolveFont(s.AmountFont);
  s.BackgroundTransparency = Math.Max(0, Math.Min(100,s.BackgroundTransparency));
  // Alpha-zero pixels on a layered window pass mouse events to the app underneath.
  byte alpha = (byte)Math.Max(1, Math.Round(255 * (100-s.BackgroundTransparency) / 100.0));
  var background = Color.FromArgb(s.BackgroundRgb);
  Element<UI.Grid>("Surface").Background = new Media.SolidColorBrush(Media.Color.FromArgb(alpha,background.R,background.G,background.B));
  window.Resources["TextColor"] = TextBrush(s.TextRgb);
  window.Resources["AccentColor"] = TextBrush(s.TodayRgb);
  window.Resources["TextShadow"] = ShadowFor(s.TextRgb);
  window.Resources["AccentShadow"] = ShadowFor(s.TodayRgb);
 }

 void FirstRunSettings(object sender, EventArgs args){
  window.ContentRendered -= FirstRunSettings;
  Edit();
 }

 void UpdatePin(){
  window.Topmost = s.Pin;
  pin.Content = s.Pin ? "已置顶" : "置顶";
 }
 void SetupMoodScroll(){
  var viewport=(UI.Grid)mood.Template.FindName("MoodViewport",mood);
  var still=(UI.TextBlock)mood.Template.FindName("StillMood",mood);
  var moving=(UI.TextBlock)mood.Template.FindName("ScrollingMood",mood);
  var offset=new Media.TranslateTransform();
  moving.RenderTransform=offset;
  Action update=()=>{
   double overflow=moving.ActualWidth-viewport.ActualWidth;
   bool play=mood.IsMouseOver && mood.IsVisible && overflow>0.5;
   offset.BeginAnimation(Media.TranslateTransform.XProperty,null);
   still.Opacity=play ? 0 : 1;
   moving.Opacity=play ? 1 : 0;
   if(!play) return;
   double end=0.4+overflow/35;
   var scroll=new Media.Animation.DoubleAnimationUsingKeyFrames{
    Duration=TimeSpan.FromSeconds(end+1.2),RepeatBehavior=Media.Animation.RepeatBehavior.Forever};
   scroll.KeyFrames.Add(new Media.Animation.DiscreteDoubleKeyFrame(0,TimeSpan.FromSeconds(.4)));
   scroll.KeyFrames.Add(new Media.Animation.LinearDoubleKeyFrame(-overflow,TimeSpan.FromSeconds(end)));
   offset.BeginAnimation(Media.TranslateTransform.XProperty,scroll);
  };
  mood.MouseEnter+=(a,b)=>update();
  mood.MouseLeave+=(a,b)=>update();
  mood.IsVisibleChanged+=(a,b)=>update();
  viewport.SizeChanged+=(a,b)=>update();
  moving.SizeChanged+=(a,b)=>update();
  update();
 }
 void UpdateMood(DateTime day){
  string value=s.MoodOn(day);
  if(value==displayedMood) return;
  displayedMood=value;
  mood.Content=value.Length==0 ? "设置心情" : value;
  mood.ToolTip=value.Length==0 ? "设置今日上班心情" : null;
 }

 static int ReadableInk(int ink,int paper){
  double a=Luminance(OpaqueColor(ink)), b=Luminance(OpaqueColor(paper));
  if((Math.Max(a,b)+.05)/(Math.Min(a,b)+.05)>=4.5) return ink;
  return b>.179 ? 0x000000 : 0xFFFFFF;
 }

 static Media.Brush Overlay(int rgb,byte alpha){
  var c=OpaqueColor(rgb);
  return new Media.SolidColorBrush(Media.Color.FromArgb(alpha,c.R,c.G,c.B));
 }

 W.Window LoadDialog(string resource){
  using(var layout=Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)){
   var dialog=(W.Window)XamlReader.Load(layout);
   dialog.Owner=window;
   dialog.FontFamily=ResolveFont(s.InterfaceFont);
   ApplyDialogTheme(dialog,s);
   return dialog;
  }
 }

 static void ApplyDialogTheme(W.Window dialog,Settings colors){
  int paper=colors.BackgroundRgb, ink=ReadableInk(colors.TextRgb,paper), accent=colors.TodayRgb;
  int visibleAccent=ReadableInk(accent,paper);
  dialog.Resources["Paper"]=TextBrush(paper);
  dialog.Resources["Ink"]=TextBrush(ink);
  dialog.Resources["Panel"]=Overlay(ink,13);
  dialog.Resources["Edge"]=Overlay(ink,38);
  dialog.Resources["Tint"]=Overlay(accent,24);
  dialog.Resources["Accent"]=TextBrush(visibleAccent);
  dialog.Resources["OnAccent"]=TextBrush(ReadableInk(0xFFFFFF,visibleAccent));
 }

 W.Window CreateMoodDialog(){
  var dialog=LoadDialog("Mood.xaml");
  var input=(UI.TextBox)dialog.FindName("Signature");
  var choices=(UI.ListBox)dialog.FindName("Choices");
  var icon=(System.Windows.Shapes.Path)dialog.FindName("PreviewIcon");
  var count=(UI.TextBlock)dialog.FindName("Count");
  var hint=(UI.TextBlock)dialog.FindName("Hint");
  var pencil=Media.Geometry.Parse("M4,16 L15,5 L19,9 L8,20 L3,21 Z M14,6 L18,10 M16,4 L17,3 Q18,2 19,3 L21,5 Q22,6 21,7 L20,8");
  foreach(UI.ListBoxItem item in choices.Items) item.Tag=Media.Geometry.Parse((string)item.Tag);
  Action refresh=()=>{
   string value=input.Text;
   UI.ListBoxItem match=null;
   foreach(UI.ListBoxItem item in choices.Items)
    if((string)item.Content==value){match=item;break;}
   choices.SelectedItem=match;
   icon.Data=match==null ? pencil : (Media.Geometry)match.Tag;
   count.Text=value.Length+" / "+input.MaxLength;
   hint.Visibility=value.Length==0 ? W.Visibility.Visible : W.Visibility.Collapsed;
  };
  choices.SelectionChanged+=(a,b)=>{
   var choice=choices.SelectedItem as UI.ListBoxItem;
   if(choice!=null && input.Text!=(string)choice.Content) input.Text=(string)choice.Content;
  };
  input.Text=s.MoodOn(DateTime.Today);
  input.TextChanged+=(a,b)=>refresh();
  refresh();
  ((UI.Border)dialog.FindName("Editor")).MouseLeftButtonDown+=(a,b)=>input.Focus();
  ((UI.DockPanel)dialog.FindName("Header")).MouseLeftButtonDown+=(a,b)=>dialog.DragMove();
  ((UI.Button)dialog.FindName("SaveMood")).Click+=(a,b)=>dialog.DialogResult=true;
  ((UI.Button)dialog.FindName("Clear")).Click+=(a,b)=>{input.Clear();dialog.DialogResult=true;};
  return dialog;
 }

 void EditMood(){
  var dialog=CreateMoodDialog();
  if(dialog.ShowDialog()!=true) return;
  var day=DateTime.Today;
  s.MoodText=((UI.TextBox)dialog.FindName("Signature")).Text.Trim();
  s.MoodDate=s.MoodText.Length==0 ? DateTime.MinValue : day;
  Save();
  UpdateMood(day);
 }
 void RefreshPay(){
  var now=DateTime.Now;var first=new DateTime(now.Year,now.Month,1);int total=0,past=0;
  UpdateMood(now);
  for(var d=first;d.Month==now.Month;d=d.AddDays(1))if(s.Works(d)){total++;if(d.Day<now.Day)past++;}
  double progress=s.Hours(now)/s.Minutes;decimal daily=s.Salary/total;
  today.Text="¥ "+(daily*(decimal)progress).ToString("N2");month.Text="¥ "+(daily*(past+(decimal)progress)).ToString("N2");
  progressFill.ScaleX = progress;
  double t=now.TimeOfDay.TotalMinutes;
  string state=!s.Works(now)?"休息日":t<s.Start?"待上班":t>=s.End?"已下班":s.Break && t>=s.Lunch && t<s.Resume?"午休中":"计薪中";
  status.Text=state+"   ·   今日进度 "+progress.ToString("P0")+"   ·   "+now.ToString("HH:mm:ss");
  detail.Text=now.ToString("yyyy 年 M 月")+"   ·   本月 "+total+" 个排班日";
 }
 void Save(){try{Directory.CreateDirectory(Path.GetDirectoryName(path));string tmp=path+".tmp";using(var f=File.Create(tmp))xml.Serialize(f,s);if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);}catch(Exception e){MessageBox.Show(this,"设置保存失败："+e.Message);}}
 static double LinearChannel(byte channel){
  double value=channel/255.0;
  return value <= 0.04045 ? value/12.92 : Math.Pow((value+0.055)/1.055,2.4);
 }
 static double Luminance(Color c){
  return .2126*LinearChannel(c.R)+.7152*LinearChannel(c.G)+.0722*LinearChannel(c.B);
 }
 Media.Effects.DropShadowEffect ShadowFor(int rgb){
  bool lightText = Luminance(Color.FromArgb(rgb)) > .179;
  var shadow = new Media.Effects.DropShadowEffect{
   Color=lightText ? Media.Colors.Black : Media.Colors.White,
   BlurRadius=2.5, ShadowDepth=0.5, Opacity=0.16+0.52*s.BackgroundTransparency/100.0
  };
  shadow.Freeze();
  return shadow;
 }

 static Color OpaqueColor(int rgb){return Color.FromArgb(unchecked((int)0xFF000000) | rgb);}

 sealed class DialogOwner : System.Windows.Forms.IWin32Window {
  public IntPtr Handle {get;private set;}
  public DialogOwner(W.Window dialog){Handle=new WindowInteropHelper(dialog).Handle;}
 }

 static readonly System.Collections.Generic.SortedDictionary<string,Media.FontFamily> fonts=InstalledFonts();
 static System.Collections.Generic.SortedDictionary<string,Media.FontFamily> InstalledFonts(){
  var result=new System.Collections.Generic.SortedDictionary<string,Media.FontFamily>(StringComparer.OrdinalIgnoreCase);
  foreach(var font in Media.Fonts.SystemFontFamilies) result[font.Source]=font;
  return result;
 }
 static Media.FontFamily ResolveFont(string name){
  Media.FontFamily font;
  return name!=null && fonts.TryGetValue(name,out font) ? font : new Media.FontFamily("Microsoft YaHei UI");
 }
 static void SetupFont(W.Window dialog,string field,string preview,string current,Action<string> select){
  var combo=(UI.ComboBox)dialog.FindName(field);
  var sample=(UI.TextBlock)dialog.FindName(preview);
  combo.ItemsSource=fonts.Keys;
  sample.FontFamily=ResolveFont(current);
  combo.SelectedItem=sample.FontFamily.Source;
  combo.SelectionChanged+=(a,b)=>{
   var name=combo.SelectedItem as string;
   if(name==null) return;
   sample.FontFamily=ResolveFont(name);
   select(name);
  };
 }

 static void SetupAppearance(W.Window dialog,Settings draft){
  SetupFont(dialog,"InterfaceFont","PreviewLabel",draft.InterfaceFont,name=>draft.InterfaceFont=name);
  SetupFont(dialog,"AmountFont","PreviewAmount",draft.AmountFont,name=>draft.AmountFont=name);
  var themes=(UI.Primitives.UniformGrid)dialog.FindName("Themes");
  var colors=(UI.StackPanel)dialog.FindName("Colors");
  var transparency=(UI.Slider)dialog.FindName("Transparency");
  var percent=(UI.TextBlock)dialog.FindName("Percent");
  var themeName=(UI.TextBlock)dialog.FindName("ThemeName");
  Action refresh=()=>{
   ApplyDialogTheme(dialog,draft);
   transparency.Value=draft.BackgroundTransparency;
   percent.Text=draft.BackgroundTransparency+"%";
   themeName.Text="自定义";
   foreach(UI.Button card in themes.Children){
    var p=(Palette)card.Tag;
    bool selected=p.Transparency==draft.BackgroundTransparency && p.Background==draft.BackgroundRgb &&
     p.Text==draft.TextRgb && p.Accent==draft.TodayRgb;
    card.BorderBrush=selected ? (Media.Brush)dialog.Resources["Accent"] : (Media.Brush)dialog.Resources["Edge"];
    if(selected) themeName.Text=p.Caption;
   }
   foreach(UI.DockPanel row in colors.Children){
    var button=(UI.Button)row.Children[0];
    int rgb=((Func<int>)button.Tag)();
    button.Content="#"+rgb.ToString("X6");
    button.Background=TextBrush(rgb);
    button.Foreground=TextBrush(ReadableInk(0xffffff,rgb));
   }
  };
  foreach(var palette in palettes){
   var p=palette;
   var sample=new UI.StackPanel();
   var strokes=new UI.StackPanel{Orientation=UI.Orientation.Horizontal,HorizontalAlignment=W.HorizontalAlignment.Center,Margin=new W.Thickness(0,2,0,6)};
   foreach(int rgb in new int[]{p.Background,p.Text,p.Accent})
    strokes.Children.Add(new UI.Border{Width=18,Height=7,Margin=new W.Thickness(1),CornerRadius=new W.CornerRadius(3),
     BorderThickness=new W.Thickness(1),BorderBrush=Overlay(p.Text,75),Background=TextBrush(rgb)});
   sample.Children.Add(strokes);
   sample.Children.Add(new UI.TextBlock{Text=p.Caption,HorizontalAlignment=W.HorizontalAlignment.Center});
   var card=new UI.Button{Content=sample,Tag=p,ToolTip=p.Name,Background=TextBrush(p.Background),Foreground=TextBrush(p.Text),
    Margin=new W.Thickness(3),BorderThickness=new W.Thickness(2)};
   W.Automation.AutomationProperties.SetName(card,p.Caption);
   card.Click+=(a,b)=>{
    draft.BackgroundRgb=p.Background;draft.TextRgb=p.Text;draft.TodayRgb=p.Accent;
    draft.BackgroundTransparency=p.Transparency;refresh();
   };
   themes.Children.Add(card);
  }
  AddColorRow(dialog,colors,"背景颜色",()=>draft.BackgroundRgb,v=>draft.BackgroundRgb=v);
  AddColorRow(dialog,colors,"今日已赚金额颜色",()=>draft.TodayRgb,v=>draft.TodayRgb=v);
  AddColorRow(dialog,colors,"其他文字颜色",()=>draft.TextRgb,v=>draft.TextRgb=v);
  colors.AddHandler(UI.Button.ClickEvent,new W.RoutedEventHandler((a,b)=>refresh()));
  transparency.ValueChanged+=(a,b)=>{
   draft.BackgroundTransparency=(int)Math.Round(transparency.Value);
   refresh();
  };
  int wheelDelta=0;
  transparency.PreviewMouseWheel+=(a,b)=>{
   wheelDelta+=b.Delta;
   transparency.Value=Math.Max(0,Math.Min(100,transparency.Value+wheelDelta/120));
   wheelDelta%=120;b.Handled=true;
  };
  refresh();
 }

 static void AddColorRow(W.Window dialog,UI.StackPanel panel,string title,Func<int> get,Action<int> set){
  var row=new UI.DockPanel{Margin=new W.Thickness(0,2,0,2)};
  var button=new UI.Button{Tag=get,Width=94,Padding=new W.Thickness(7,3,7,3),BorderThickness=new W.Thickness(1)};
  button.SetResourceReference(UI.Control.BorderBrushProperty,"Edge");
  W.Automation.AutomationProperties.SetName(button,"选择"+title);
  UI.DockPanel.SetDock(button,UI.Dock.Right);
  button.Click+=(a,b)=>{
   using(var picker=new ColorDialog{Color=OpaqueColor(get()),FullOpen=true})
    if(picker.ShowDialog(new DialogOwner(dialog))==DialogResult.OK) set(picker.Color.ToArgb() & 0xffffff);
  };
  row.Children.Add(button);
  row.Children.Add(new UI.TextBlock{Text=title,VerticalAlignment=W.VerticalAlignment.Center});
  panel.Children.Add(row);
 }

 static bool ReadMinutes(UI.TextBox input,out int minutes){
  DateTime time;
  bool ok=DateTime.TryParseExact(input.Text.Trim(),new string[]{"H:mm","HH:mm"},CultureInfo.InvariantCulture,DateTimeStyles.None,out time);
  minutes=time.Hour*60+time.Minute;
  return ok;
 }

 W.Window CreateSettingsDialog(Settings draft){
  var dialog=LoadDialog("Settings.xaml");
  dialog.MaxHeight=W.SystemParameters.WorkArea.Height;
  dialog.MaxWidth=W.SystemParameters.WorkArea.Width;
  ((UI.DockPanel)dialog.FindName("Header")).MouseLeftButtonDown+=(a,b)=>dialog.DragMove();
  var payTab=(UI.RadioButton)dialog.FindName("PayTab");
  var lookTab=(UI.RadioButton)dialog.FindName("LookTab");
  var body=(UI.ScrollViewer)dialog.FindName("Body");
  Action switchTab=()=>{
   bool pay=payTab.IsChecked==true;
   ((UI.StackPanel)dialog.FindName("PayPage")).Visibility=pay ? W.Visibility.Visible : W.Visibility.Collapsed;
   ((UI.StackPanel)dialog.FindName("LookPage")).Visibility=pay ? W.Visibility.Collapsed : W.Visibility.Visible;
   body.ScrollToTop();
  };
  payTab.Checked+=(a,b)=>switchTab();
  lookTab.Checked+=(a,b)=>switchTab();
  var salary=(UI.TextBox)dialog.FindName("Salary");
  salary.Text=draft.Salary.ToString("N2");
  var privacy=(UI.CheckBox)dialog.FindName("Privacy");
  privacy.IsChecked=draft.PrivacyMode;
  var lunchBreak=(UI.CheckBox)dialog.FindName("LunchBreak");
  lunchBreak.IsChecked=draft.Break;
  var days=(UI.Primitives.UniformGrid)dialog.FindName("Days");
  for(int i=0;i<7;i++){
   var day=new UI.Primitives.ToggleButton{Content="一二三四五六日"[i].ToString(),IsChecked=(draft.Days&(1<<i))!=0,
    Style=(W.Style)dialog.Resources["Pill"],Margin=new W.Thickness(2,0,2,0)};
   W.Automation.AutomationProperties.SetName(day,"星期"+day.Content);
   days.Children.Add(day);
  }
  Func<string,int,UI.TextBox> timeField=(name,minutes)=>{
   var input=(UI.TextBox)dialog.FindName(name);
   input.Text=DateTime.Today.AddMinutes(minutes).ToString("HH:mm",CultureInfo.InvariantCulture);
   return input;
  };
  var start=timeField("Start",draft.Start);
  var end=timeField("End",draft.End);
  var lunch=timeField("Lunch",draft.Lunch);
  var resume=timeField("Resume",draft.Resume);
  SetupAppearance(dialog,draft);
  var error=(UI.TextBlock)dialog.FindName("Error");
  Action<string,UI.Control> invalid=(message,control)=>{
   payTab.IsChecked=true;error.Text=message;error.Visibility=W.Visibility.Visible;control.Focus();
  };
  ((UI.Button)dialog.FindName("SaveSettings")).Click+=(a,b)=>{
   decimal amount;
   if(!decimal.TryParse(salary.Text,NumberStyles.Number,CultureInfo.CurrentCulture,out amount) ||
      amount<.01m || amount>100000000 || decimal.Round(amount,2)!=amount){
    invalid("月工资须在 0.01 到 100,000,000 元之间，最多两位小数。",salary);return;
   }
   int begin,finish,from,to;
   if(!ReadMinutes(start,out begin)){invalid("请输入上班时间，例如 09:00。",start);return;}
   if(!ReadMinutes(end,out finish) || finish<=begin){invalid("下班时间须晚于上班时间，例如 18:00。",end);return;}
   bool hasLunch=lunchBreak.IsChecked==true;
   bool validFrom=ReadMinutes(lunch,out from),validTo=ReadMinutes(resume,out to);
   if(hasLunch && (!validFrom || !validTo || from<begin || from>=to || to>finish || to-from>=finish-begin)){
    invalid("午休须在工作时段内，并保留有效计薪时间。",lunch);return;
   }
   int mask=0;
   for(int i=0;i<days.Children.Count;i++)
    if(((UI.Primitives.ToggleButton)days.Children[i]).IsChecked==true) mask|=1<<i;
   if(mask==0){invalid("请至少选择一个工作日。",(UI.Control)days.Children[0]);return;}
   draft.Salary=amount;draft.Start=begin;draft.End=finish;draft.Break=hasLunch;
   if(validFrom) draft.Lunch=from;
   if(validTo) draft.Resume=to;
   draft.Days=mask;draft.PrivacyMode=privacy.IsChecked==true;
   dialog.DialogResult=true;
  };
  return dialog;
 }

 void Edit(){
  var draft=s.Copy();
  var dialog=CreateSettingsDialog(draft);
  if(dialog.ShowDialog()!=true) return;
  s=draft;
  ApplyAppearance();ApplyPrivacyMode();Save();RefreshPay();
 }
 [STAThread] static void Main(){Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);var app=new W.Application();app.Run(new Wallet().window);}
}

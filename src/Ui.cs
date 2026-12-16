using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Markup;
using System.Windows.Shapes;
using System.Windows.Media.Effects;
using Path = System.Windows.Shapes.Path;

namespace AirPilot
{
    internal static class Ui
    {
        public const string Ink = "#F5F6FE", Soft = "#B5BBD1", Muted = "#959EB8",
            Violet = "#AAA7FF", Mint = "#68E5CA", Ground = "#131622",
            Panel = "#202435", Line = "#32384E", Clear = "#00000000";
        public static bool Chinese = true;
        public static string L(string zh, string en) { return Chinese ? zh : en; }
        public static readonly FontFamily Font = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
        public static Color C(string color) { return (Color)ColorConverter.ConvertFromString(color); }
        public static SolidColorBrush B(string color) { var b = new SolidColorBrush(C(color)); b.Freeze(); return b; }
        public static LinearGradientBrush Gradient(string a, string b, double angle)
        {
            return new LinearGradientBrush(C(a), C(b), angle);
        }
        public static TextBlock Txt(string text, double size = 13, string color = Ink, bool bold = false)
        {
            return new TextBlock { Text = text, FontSize = size, FontFamily = Font, Foreground = B(color),
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        }
        public static TextBlock Wrap(string text, double size = 13, string color = Soft)
        {
            var t = Txt(text, size, color); t.TextWrapping = TextWrapping.Wrap;
            t.LineHeight = size * 1.54; return t;
        }
        public static T Margin<T>(this T child, double l, double t, double r, double b) where T : FrameworkElement
        { child.Margin = new Thickness(l,t,r,b); return child; }
        public static Border Box(UIElement child, string bg, double radius, string stroke = null)
        {
            return new Border { Background = B(bg), CornerRadius = new CornerRadius(radius),
                BorderThickness = new Thickness(stroke == null ? 0 : 1), BorderBrush = B(stroke ?? Clear), Child = child };
        }
        public static StackPanel Row(params UIElement[] items)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var x in items) p.Children.Add(x); return p;
        }
        public static DockPanel LineUp(UIElement left, UIElement right, UIElement fill)
        {
            var p = new DockPanel();
            if (right != null) { DockPanel.SetDock(right, Dock.Right); p.Children.Add(right); }
            if (left != null) { DockPanel.SetDock(left, Dock.Left); p.Children.Add(left); }
            if (fill != null) p.Children.Add(fill); return p;
        }
        public static TextBlock Icon(string glyph, int size = 15, string color = Ink)
        {
            var icon = Txt(glyph, size, color);
            icon.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            icon.HorizontalAlignment = HorizontalAlignment.Center; return icon;
        }
        static ControlTemplate buttonSkin;
        public static Button Btn(object content, Action onClick, string bg = Clear, string fg = Ink,
                                 double height = 34, double padding = 11, string tip = null)
        {
            if (buttonSkin == null) buttonSkin = (ControlTemplate)XamlReader.Parse(
                @"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>
                    <Grid><Border Background='{TemplateBinding Background}' CornerRadius='9'/>
                    <Border x:Name='hover' CornerRadius='9' BorderThickness='1'/>
                    <ContentPresenter Margin='{TemplateBinding Padding}' VerticalAlignment='Center'
                    HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' RecognizesAccessKey='False'/></Grid>
                    <ControlTemplate.Triggers>
                    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='hover' Property='Background' Value='#20FFFFFF'/></Trigger>
                    <Trigger Property='IsPressed' Value='True'><Setter TargetName='hover' Property='Background' Value='#30000000'/></Trigger>
                    <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='hover' Property='BorderBrush' Value='#A5A2FF'/></Trigger>
                    <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='.43'/></Trigger>
                    </ControlTemplate.Triggers></ControlTemplate>");
            var b = new Button { Content = content, Background = B(bg), Foreground = B(fg),
                FontFamily = Font, FontSize = 13, Cursor = Cursors.Hand, Template = buttonSkin,
                Padding = new Thickness(padding, 0, padding, 0), Height = height, ToolTip = tip,
                VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center };
            if (tip != null) AutomationProperties.SetName(b, tip);
            if (onClick != null) b.Click += delegate { onClick(); };
            return b;
        }
        public static Button Tool(string glyph, string tip, Action action)
        {
            var b = Btn(Icon(glyph,15,Soft), action, Clear, Ink, 31, 0, tip);
            b.Width = 32; return b;
        }
        public static TextBox Edit(string name, string value = "")
        {
            var e = new TextBox { BorderThickness = new Thickness(0), Foreground = B(Ink),
                CaretBrush = B(Violet), SelectionBrush = B(Violet), FontSize = 14, FontFamily = Font,
                Background = Brushes.Transparent, Text = value, VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(0), MinHeight = 26 };
            AutomationProperties.SetName(e, name);
            return e;
        }
        public static Border InputBox(UIElement edit)
        {
            var box = Box(edit, "#111420", 9, Line);
            box.Padding = new Thickness(11,5,11,5); return box;
        }
        public static void Style(Window win, double width, string title)
        {
            win.Title = title; win.Width = width; win.FontFamily = Font;
            win.WindowStyle = WindowStyle.None; win.AllowsTransparency = true;
            win.ResizeMode = ResizeMode.NoResize; win.Foreground = B(Ink);
            win.Background = Brushes.Transparent; win.UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(win, TextFormattingMode.Display);
            win.Icon = Logo(64).Source;
            if (!SystemParameters.HighContrast)
                win.Resources[typeof(ScrollBar)] = ScrollSkin();
        }
        static Style scrollSkin;
        static Style ScrollSkin()
        {
            if(scrollSkin==null)scrollSkin=(Style)XamlReader.Parse(
                @"<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>
                    <Style.Triggers>
                      <Trigger Property='Orientation' Value='Vertical'>
                        <Setter Property='Width' Value='12'/>
                        <Setter Property='Template'><Setter.Value>
                          <ControlTemplate TargetType='ScrollBar'>
                            <Grid Background='Transparent'>
                              <Grid.Resources>
                                <ControlTemplate x:Key='Page' TargetType='RepeatButton'>
                                  <Border Background='Transparent'/>
                                </ControlTemplate>
                              </Grid.Resources>
                              <Track x:Name='PART_Track' Orientation='Vertical' IsDirectionReversed='True'>
                                <Track.DecreaseRepeatButton>
                                  <RepeatButton Template='{StaticResource Page}' Command='ScrollBar.PageUpCommand' Focusable='False'/>
                                </Track.DecreaseRepeatButton>
                                <Track.Thumb>
                                  <Thumb MinHeight='18'><Thumb.Template><ControlTemplate TargetType='Thumb'>
                                    <Border x:Name='Grip' Background='#555B78' Margin='3,2' CornerRadius='3'/>
                                    <ControlTemplate.Triggers>
                                      <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Grip' Property='Background' Value='#999ADC'/></Trigger>
                                      <Trigger Property='IsDragging' Value='True'><Setter TargetName='Grip' Property='Background' Value='#AAA7FF'/></Trigger>
                                    </ControlTemplate.Triggers>
                                  </ControlTemplate></Thumb.Template></Thumb>
                                </Track.Thumb>
                                <Track.IncreaseRepeatButton>
                                  <RepeatButton Template='{StaticResource Page}' Command='ScrollBar.PageDownCommand' Focusable='False'/>
                                </Track.IncreaseRepeatButton>
                              </Track>
                            </Grid>
                          </ControlTemplate>
                        </Setter.Value></Setter>
                      </Trigger>
                    </Style.Triggers>
                  </Style>");
            return scrollSkin;
        }
        public static Border Shell(UIElement child)
        {
            var b = Box(child, Ground, 21, "#41455D").Margin(15,14,15,18);
            b.Effect = new DropShadowEffect { BlurRadius = 23, ShadowDepth = 4, Opacity = 0.33,
                Color = Colors.Black, RenderingBias = RenderingBias.Quality };
            return b;
        }
        public static void Draggable(Window window, UIElement surface)
        {
            surface.MouseLeftButtonDown += (s,e) => {
                if (e.ButtonState == MouseButtonState.Pressed && !e.Handled) {
                    try { window.DragMove(); } catch (InvalidOperationException) { }
                }
            };
        }
        public static void Place(Window win, bool right)
        {
            var area = SystemParameters.WorkArea;
            win.Left = right ? area.Right - win.Width - 14 : area.Left + (area.Width - win.Width) * .5;
            win.Top = area.Top + Math.Max(0,(area.Height - win.Height)*.46);
        }
        public static Image Logo(double size)
        {
            var g = new DrawingGroup();
            using (var d = g.Open()) {
                d.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,64,64));
                Draw(d, "M 2,32 L 59,5 Q 63,3 61,9 L 40,59 Q 39,62 37,59 L 25,39 Z", Gradient("#97FFE7","#7371FF",60));
                Draw(d, "M 25,39 L 60,6 33,42 25,53 Z", B("#4548A5"));
                Draw(d, "M 2,32 L 59,5 25,39 Z", Gradient("#FFF9FF","#94F7F1",25));
                Draw(d, "M 25,53 L 33,42 35,49 Z", B("#A2B4FF"));
            }
            g.Freeze(); var src = new DrawingImage(g); src.Freeze();
            return new Image { Source = src, Width = size, Height = size };
        }
        static void Draw(DrawingContext d, string path, Brush fill)
        { d.DrawGeometry(fill, null, Geometry.Parse(path)); }

        // Night flight, drawn at device resolution. No remote assets or fonts.
        public static Image Horizon()
        {
            var group = new DrawingGroup();
            group.ClipGeometry = new RectangleGeometry(new Rect(0,0,408,130),14,14);
            using (var d = group.Open()) {
                d.DrawRectangle(Gradient("#1F2442","#4A5085",26),null,new Rect(0,0,408,130));
                var glow = new RadialGradientBrush(C("#DEFFB8A5"), C("#00655EEA"));
                d.DrawEllipse(glow,null,new Point(315,115),197,128);
                var rnd = new Random(17);
                for (int i=0; i<82;i++) {
                    double size = .3 + rnd.NextDouble()*.75;
                    d.DrawEllipse(B(i%4==0 ? "#E3D4FF" : "#76E8DEFF"),null,new Point(rnd.Next(408),rnd.Next(95)),size,size);
                }
                d.DrawEllipse(Gradient("#FFF8EB","#FFBFA6",90),null,new Point(329,90),26,26);
                Draw(d, "M 0,81 L 44,66 73,77 134,69 171,80 204,71 246,92 274,86 297,97 335,88 360,96 409,71 409,132 0,132 Z",B("#65639B"));
                Draw(d, "M 0,72 L 62,90 113,82 154,90 205,99 243,95 303,111 350,100 387,87 409,85 409,132 0,132 Z",B("#424775"));
                Draw(d, "M 0,94 L 29,82 55,95 117,96 174,102 238,108 294,117 337,113 382,100 409,96 409,132 0,132 Z",B("#272E54"));
                Draw(d, "M 0,94 L 51,103 100,101 141,112 205,116 271,121 334,122 391,113 409,112 409,132 0,132 Z",B("#1F2542"));
                var trail = new Pen(B("#C6FEFFFF"),1.3){DashStyle = new DashStyle(new double[]{3,4},0)};
                d.DrawGeometry(null,trail,Geometry.Parse("M 161,105 C 209,65 240,80 231,55 C 222,36 202,67 232,71 C 245,73 259,66 289,45"));
                d.PushTransform(new TranslateTransform(273,10));
                d.PushTransform(new RotateTransform(9,32,32));
                d.DrawImage(Logo(48).Source, new Rect(0,0,52,52));
                d.Pop(); d.Pop();
                d.DrawRectangle(new LinearGradientBrush(C("#C31B2039"), C("#001B2039"), 0),null,new Rect(0,0,260,130));
            }
            group.Freeze();
            return new Image { Stretch = Stretch.Fill, Source = new DrawingImage(group) };
        }

        public static void ToPng(FrameworkElement element, string path, double scale = 1)
        {
            element.UpdateLayout();
            int w = (int)Math.Ceiling(element.ActualWidth*scale);
            int h = (int)Math.Ceiling(element.ActualHeight*scale);
            var drawing = new DrawingVisual();
            using (var dc = drawing.RenderOpen()) {
                var brush = new VisualBrush(element) { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute,
                    Viewbox = new Rect(VisualTreeHelper.GetOffset(element).X,VisualTreeHelper.GetOffset(element).Y,
                        element.ActualWidth,element.ActualHeight) };
                dc.DrawRectangle(brush,null,new Rect(0,0,w,h));
            }
            var bmp = new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
            bmp.Render(drawing);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bmp));
            using (var s = File.Create(path)) png.Save(s);
        }
    }
}

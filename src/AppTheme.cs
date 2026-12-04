using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nivorak
{
    internal static class AppTheme
    {
        internal static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es-ES");
        internal static readonly Brush Background = ColorBrush("#080F19");
        internal static readonly Brush Header = ColorBrush("#0C1522");
        internal static readonly Brush Panel = ColorBrush("#101C2B");
        internal static readonly Brush Card = ColorBrush("#152437");
        internal static readonly Brush Stroke = ColorBrush("#25394F");
        internal static readonly Brush Text = ColorBrush("#F3F7FD");
        internal static readonly Brush Muted = ColorBrush("#A9BDD3");
        internal static readonly Brush Cyan = ColorBrush("#6FDEFA");
        internal static readonly Brush CyanInk = ColorBrush("#061C29");
        internal static readonly Brush Mint = ColorBrush("#73E1C6");
        internal static readonly Brush Amber = ColorBrush("#FFD38A");
        internal static readonly Brush Rose = ColorBrush("#FDA4AF");
        internal static readonly FontFamily Font = new FontFamily("Segoe UI");
        internal static readonly FontFamily Symbols = new FontFamily("Segoe MDL2 Assets");
        private static readonly Style RoundedButton = (Style)XamlReader.Parse(
            @"<Style TargetType='Button' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                     xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
              <Setter Property='Template'>
                <Setter.Value>
                  <ControlTemplate TargetType='Button'>
                    <Border x:Name='Frame' Background='{TemplateBinding Background}'
                            BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}'
                            CornerRadius='8' Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
                      <ContentPresenter HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'
                                        VerticalAlignment='Center' RecognizesAccessKey='True'/>
                    </Border>
                    <ControlTemplate.Triggers>
                      <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Frame' Property='Opacity' Value='.84'/></Trigger>
                      <Trigger Property='IsPressed' Value='True'><Setter TargetName='Frame' Property='Opacity' Value='.66'/></Trigger>
                      <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Frame' Property='BorderBrush' Value='#6FDEFA'/><Setter TargetName='Frame' Property='BorderThickness' Value='2'/></Trigger>
                      <Trigger Property='IsEnabled' Value='False'><Setter TargetName='Frame' Property='Opacity' Value='.46'/></Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>");

        internal static SolidColorBrush ColorBrush(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }

        internal static Brush PriorityColor(Priority priority)
        {
            switch (priority)
            {
                case Priority.Critical: return Rose;
                case Priority.Urgent: return Amber;
                default: return Mint;
            }
        }

        internal static string PriorityName(Priority priority)
        {
            switch (priority)
            {
                case Priority.Critical: return "Muy urgente";
                case Priority.Urgent: return "Urgente";
                default: return "No corre prisa";
            }
        }

        internal static TextBlock Label(string value, double size, Brush color, FontWeight weight)
        {
            return new TextBlock
            {
                Text = value,
                FontFamily = Font,
                FontSize = size,
                Foreground = color,
                FontWeight = weight,
                TextWrapping = TextWrapping.Wrap
            };
        }

        internal static TextBlock Glyph(string value, double size, Brush color)
        {
            return new TextBlock
            {
                Text = value,
                FontFamily = Symbols,
                FontSize = size,
                Foreground = color,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        internal static Button Button(string title, Brush background, Brush foreground, Action onClick)
        {
            var button = new Button
            {
                Style = RoundedButton,
                Content = title,
                Foreground = foreground,
                Background = background,
                BorderBrush = background == Card || background == Panel ? Stroke : Brushes.Transparent,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(13, 8, 13, 8),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                FontFamily = Font,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand
            };
            if (onClick != null) button.Click += delegate { onClick(); };
            return button;
        }

        internal static Button IconButton(string glyph, string title, Brush foreground, Action onClick)
        {
            var button = Button(title, Brushes.Transparent, foreground, onClick);
            button.Content = Glyph(glyph, 13, foreground);
            button.Width = 33;
            button.Height = 33;
            button.Padding = new Thickness(0);
            button.ToolTip = title;
            AutomationProperties.SetName(button, title);
            return button;
        }

        internal static ScrollViewer Scroll(UIElement content)
        {
            return new ScrollViewer
            {
                Content = content,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
        }

        internal static Border Surface(Brush background, double radius, Thickness padding)
        {
            return new Border
            {
                Background = background,
                CornerRadius = new CornerRadius(radius),
                BorderBrush = Stroke,
                BorderThickness = new Thickness(1),
                Padding = padding
            };
        }

        internal static TextBox Input(string value)
        {
            return new TextBox
            {
                Text = value,
                Foreground = Text,
                Background = Background,
                CaretBrush = Text,
                BorderBrush = Stroke,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(9, 8, 9, 8),
                FontSize = 14,
                VerticalContentAlignment = VerticalAlignment.Center
            };
        }

        internal static BitmapImage Brand()
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Nivorak.Brand.jpg"))
            {
                if (stream == null) return null;
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }

        internal static string DayLabel(DateTime day)
        {
            string date = day.ToString("dddd, d 'de' MMMM", Spanish);
            return Spanish.TextInfo.ToUpper(date.Substring(0, 1)) + date.Substring(1);
        }
    }
}

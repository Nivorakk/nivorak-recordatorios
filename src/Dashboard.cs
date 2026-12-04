using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Nivorak
{
    internal sealed partial class MainWindow
    {
        private readonly StackPanel[] _columns = new StackPanel[3];
        private readonly TextBlock[] _counts = new TextBlock[3];
        private TextBlock _dayText;
        private Button _connectionButton;
        private Button _completedButton;
        private Button _refreshButton;
        private TextBlock _agendaCount;
        private TextBlock _agendaStatus;
        private TextBlock _accountLabel;
        private StackPanel _agendaItems;

        private UIElement BuildDashboard(BitmapImage brand)
        {
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(67) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.Children.Add(BuildHeader(brand));

            var page = new Grid { Margin = new Thickness(27, 22, 27, 25) };
            page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.Children.Add(page);
            Grid.SetRow(page, 1);
            page.Children.Add(BuildHero(brand));

            var content = new Grid { Margin = new Thickness(0, 22, 0, 0) };
            content.ColumnDefinitions.Add(new ColumnDefinition());
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            var agendaColumn = new ColumnDefinition { Width = new GridLength(314) };
            content.ColumnDefinitions.Add(agendaColumn);
            content.Children.Add(BuildBoard());
            Border agenda = BuildAgenda();
            content.Children.Add(agenda);
            Grid.SetColumn(agenda, 2);
            page.Children.Add(content);
            Grid.SetRow(content, 1);
            SizeChanged += delegate
            {
                agendaColumn.Width = new GridLength(ActualWidth < 1060 ? 258 : 314);
            };
            return root;
        }

        private UIElement BuildHeader(BitmapImage brand)
        {
            var frame = new Border
            {
                Background = AppTheme.Header,
                BorderBrush = AppTheme.Stroke,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(27, 0, 27, 0)
            };
            var row = new DockPanel { LastChildFill = false };
            frame.Child = row;
            var logo = new Rectangle
            {
                Width = 39,
                Height = 39,
                RadiusX = 9,
                RadiusY = 9,
                Fill = brand == null ? AppTheme.Panel : new ImageBrush(brand) { Stretch = Stretch.UniformToFill },
                Stroke = AppTheme.Stroke,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(logo);
            var name = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(11, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            name.Children.Add(AppTheme.Label("nivorak", 20, AppTheme.Text, FontWeights.Bold));
            var product = AppTheme.Label("recordatorios", 19, AppTheme.Muted, FontWeights.Normal);
            product.Margin = new Thickness(5, 1, 0, 0);
            name.Children.Add(product);
            row.Children.Add(name);

            _connectionButton = AppTheme.Button("Conectar Outlook", AppTheme.Card, AppTheme.Text, ConnectCalendar);
            _connectionButton.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(_connectionButton, Dock.Right);
            row.Children.Add(_connectionButton);

            _telegramButton = AppTheme.Button("Conectar Telegram", AppTheme.Card, AppTheme.Text, OpenTelegram);
            _telegramButton.VerticalAlignment = VerticalAlignment.Center;
            _telegramButton.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(_telegramButton, Dock.Right);
            row.Children.Add(_telegramButton);
            RenderTelegramButton();
            return frame;
        }

        private Border BuildHero(BitmapImage brand)
        {
            var gradient = new LinearGradientBrush();
            gradient.StartPoint = new Point(0, .2);
            gradient.EndPoint = new Point(1, .7);
            gradient.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#111F32"), 0));
            gradient.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#15334B"), .65));
            gradient.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#0A1320"), 1));
            var frame = AppTheme.Surface(gradient, 16, new Thickness(0));
            var layer = new Grid { MinHeight = 174, ClipToBounds = true };
            frame.Child = layer;
            if (brand != null)
            {
                var artwork = new Image
                {
                    Source = brand,
                    Width = 205,
                    Height = 165,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 26, 0),
                    OpacityMask = new RadialGradientBrush(Colors.White, Colors.Transparent)
                    {
                        RadiusX = .68,
                        RadiusY = .69,
                        GradientStops = new GradientStopCollection
                        {
                            new GradientStop(Colors.White, .54),
                            new GradientStop(Colors.Transparent, 1)
                        }
                    }
                };
                layer.Children.Add(artwork);
            }
            var content = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(23, 15, 216, 15)
            };
            _dayText = AppTheme.Label(AppTheme.DayLabel(DateTime.Today), 13, AppTheme.Cyan, FontWeights.SemiBold);
            content.Children.Add(_dayText);
            var heading = AppTheme.Label("Mis recordatorios", 34, AppTheme.Text, FontWeights.SemiBold);
            heading.Margin = new Thickness(0, 2, 0, 12);
            content.Children.Add(heading);
            var add = AppTheme.Button("+  Añadir recordatorio", AppTheme.Cyan, AppTheme.CyanInk,
                delegate { EditReminder(null, Priority.Normal); });
            add.HorizontalAlignment = HorizontalAlignment.Left;
            add.ToolTip = "Añadir recordatorio (Ctrl + N)";
            add.Padding = new Thickness(13, 9, 13, 9);
            AutomationProperties.SetName(add, "Añadir recordatorio");
            content.Children.Add(add);
            layer.Children.Add(content);
            return frame;
        }

        private UIElement BuildBoard()
        {
            var board = new Grid();
            board.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            board.RowDefinitions.Add(new RowDefinition());
            var toolbar = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 12) };
            var label = AppTheme.Label("Por prioridad", 21, AppTheme.Text, FontWeights.SemiBold);
            label.VerticalAlignment = VerticalAlignment.Center;
            toolbar.Children.Add(label);
            _completedButton = AppTheme.Button("", AppTheme.Card, AppTheme.Muted, delegate
            {
                _showDone = !_showDone;
                RenderBoard();
            });
            DockPanel.SetDock(_completedButton, Dock.Right);
            toolbar.Children.Add(_completedButton);
            board.Children.Add(toolbar);

            var columns = new Grid();
            for (int i = 0; i < _columns.Length; i++)
            {
                Priority priority = (Priority)i;
                columns.ColumnDefinitions.Add(new ColumnDefinition());
                var panel = AppTheme.Surface(AppTheme.Panel, 13, new Thickness(10, 12, 10, 8));
                panel.Margin = new Thickness(i == 0 ? 0 : 5, 0, i == _columns.Length - 1 ? 0 : 5, 0);
                columns.Children.Add(panel);
                Grid.SetColumn(panel, i);
                var dock = new DockPanel { LastChildFill = true };
                panel.Child = dock;

                var heading = new DockPanel { LastChildFill = true, Margin = new Thickness(2, 0, 2, 9) };
                DockPanel.SetDock(heading, Dock.Top);
                dock.Children.Add(heading);
                var color = AppTheme.PriorityColor(priority);
                var dot = new Ellipse
                {
                    Width = 8, Height = 8, Fill = color, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0)
                };
                heading.Children.Add(dot);
                var count = AppTheme.Label("", 12, color, FontWeights.Bold);
                count.HorizontalAlignment = HorizontalAlignment.Center;
                count.VerticalAlignment = VerticalAlignment.Center;
                var badge = new Border
                {
                    Background = AppTheme.Background,
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(5, 2, 5, 2),
                    MinWidth = 25,
                    Child = count
                };
                _counts[i] = count;
                DockPanel.SetDock(badge, Dock.Right);
                heading.Children.Add(badge);
                var name = AppTheme.Label(AppTheme.PriorityName(priority), 14, color, FontWeights.SemiBold);
                name.VerticalAlignment = VerticalAlignment.Center;
                name.Margin = new Thickness(0, 0, 4, 0);
                heading.Children.Add(name);

                _columns[i] = new StackPanel();
                dock.Children.Add(AppTheme.Scroll(_columns[i]));
            }
            board.Children.Add(columns);
            Grid.SetRow(columns, 1);
            return board;
        }

        private Border BuildAgenda()
        {
            var surface = AppTheme.Surface(AppTheme.Panel, 13, new Thickness(15, 12, 15, 12));
            var dock = new DockPanel { LastChildFill = true };
            surface.Child = dock;

            var top = new StackPanel();
            DockPanel.SetDock(top, Dock.Top);
            dock.Children.Add(top);
            var heading = new DockPanel { LastChildFill = true };
            var glyph = AppTheme.Glyph("\uE787", 16, AppTheme.Cyan);
            glyph.Margin = new Thickness(0, 0, 7, 0);
            heading.Children.Add(glyph);
            _refreshButton = AppTheme.IconButton("\uE72C", "Actualizar agenda de hoy", AppTheme.Cyan, RefreshCalendar);
            DockPanel.SetDock(_refreshButton, Dock.Right);
            heading.Children.Add(_refreshButton);
            var title = AppTheme.Label("Agenda de hoy", 19, AppTheme.Text, FontWeights.SemiBold);
            title.VerticalAlignment = VerticalAlignment.Center;
            heading.Children.Add(title);
            top.Children.Add(heading);
            _accountLabel = AppTheme.Label("", 12, AppTheme.Mint, FontWeights.Normal);
            _accountLabel.TextTrimming = TextTrimming.CharacterEllipsis;
            _accountLabel.TextWrapping = TextWrapping.NoWrap;
            _accountLabel.Margin = new Thickness(0, 0, 0, 5);
            top.Children.Add(_accountLabel);
            _agendaCount = AppTheme.Label("", 12, AppTheme.Muted, FontWeights.Normal);
            top.Children.Add(_agendaCount);
            _agendaStatus = AppTheme.Label("", 12, AppTheme.Amber, FontWeights.Normal);
            _agendaStatus.Margin = new Thickness(0, 3, 0, 4);
            _agendaStatus.MaxHeight = 76;
            _agendaStatus.TextTrimming = TextTrimming.CharacterEllipsis;
            top.Children.Add(_agendaStatus);
            top.Children.Add(new Border
            {
                Background = AppTheme.Stroke,
                Height = 1,
                Margin = new Thickness(0, 8, 0, 10)
            });

            _agendaItems = new StackPanel();
            dock.Children.Add(AppTheme.Scroll(_agendaItems));
            return surface;
        }

        private void RenderBoard()
        {
            int done = _reminders.Count(item => item.IsDone && !item.DeleteAfterSync);
            _completedButton.Content = _showDone ? "Ver pendientes" : "Completados · " + done;
            for (int i = 0; i < _columns.Length; i++)
            {
                Priority priority = (Priority)i;
                StackPanel column = _columns[i];
                column.Children.Clear();
                var entries = _reminders.Where(item => item.Priority == priority &&
                    item.IsDone == _showDone && !item.DeleteAfterSync)
                    .OrderByDescending(item => item.CreatedAt).ToList();
                _counts[i].Text = entries.Count.ToString();
                foreach (Reminder reminder in entries) column.Children.Add(ReminderCard(reminder));
                if (entries.Count == 0)
                {
                    var empty = AppTheme.Label(_showDone ? "Sin completados" : "Sin recordatorios",
                        12, AppTheme.Muted, FontWeights.Normal);
                    empty.Margin = new Thickness(2, 3, 0, 7);
                    column.Children.Add(empty);
                }
                if (!_showDone)
                {
                    var add = AppTheme.Button("+  Añadir", Brushes.Transparent, AppTheme.PriorityColor(priority),
                        delegate { EditReminder(null, priority); });
                    AutomationProperties.SetName(add, "Añadir a " + AppTheme.PriorityName(priority));
                    add.HorizontalAlignment = HorizontalAlignment.Left;
                    add.Padding = new Thickness(4, 5, 5, 5);
                    column.Children.Add(add);
                }
            }
        }

        private UIElement ReminderCard(Reminder item)
        {
            var surface = AppTheme.Surface(AppTheme.Card, 9, new Thickness(7, 3, 6, 7));
            surface.Margin = new Thickness(0, 0, 0, 7);
            var stack = new StackPanel();
            surface.Child = stack;
            var titleRow = new DockPanel { LastChildFill = true };
            var done = AppTheme.IconButton(item.IsDone ? "\uE73E" : "\uE739",
                item.IsDone ? "Volver a pendientes" : "Marcar como hecho",
                item.IsDone ? AppTheme.Mint : AppTheme.Muted, delegate { SetDone(item.Id); });
            done.Width = 25;
            titleRow.Children.Add(done);
            var entry = AppTheme.Button(item.Title, Brushes.Transparent, AppTheme.Text,
                delegate { EditReminder(item.Id, item.Priority); });
            var title = AppTheme.Label(item.Title, 13, AppTheme.Text, FontWeights.SemiBold);
            title.MaxHeight = 54;
            if (item.IsDone) title.TextDecorations = TextDecorations.Strikethrough;
            entry.Content = title;
            entry.Padding = new Thickness(3, 5, 3, 5);
            entry.HorizontalContentAlignment = HorizontalAlignment.Left;
            entry.ToolTip = "Editar «" + item.Title + "»";
            AutomationProperties.SetName(entry, item.Title);
            titleRow.Children.Add(entry);
            stack.Children.Add(titleRow);
            if (!string.IsNullOrWhiteSpace(item.Notes))
            {
                var note = AppTheme.Label(item.Notes, 12, AppTheme.Muted, FontWeights.Normal);
                note.MaxHeight = 33;
                note.TextTrimming = TextTrimming.CharacterEllipsis;
                note.Margin = new Thickness(5, 0, 2, 3);
                stack.Children.Add(note);
            }
            if (item.StartsAt.HasValue)
            {
                string time = item.StartsAt.Value.ToLocalTime().ToString("d MMM · HH:mm", AppTheme.Spanish);
                var when = AppTheme.Label(time, 12, AppTheme.Cyan, FontWeights.SemiBold);
                when.Margin = new Thickness(5, 3, 2, 0);
                stack.Children.Add(when);
            }
            if (item.PendingSync != CalendarSync.None)
            {
                string pending = item.PendingSync == CalendarSync.Remove ? "Pendiente de quitar del calendario" :
                    "Pendiente de sincronizar";
                var status = AppTheme.Label(pending, 11, AppTheme.Amber, FontWeights.Normal);
                status.Margin = new Thickness(5, 4, 2, 0);
                stack.Children.Add(status);
            }
            return surface;
        }

        private void RenderAgenda()
        {
            bool connected = _calendar.IsConnected;
            _dayText.Text = AppTheme.DayLabel(DateTime.Today);
            _agendaCount.Text = _events.Count == 1 ? "1 evento" : _events.Count + " eventos";
            _agendaCount.Visibility = connected && _events.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _connectionButton.Content = connected ? "Desconectar " + ActiveCalendarName : "Conectar Outlook";
            _connectionButton.IsEnabled = !_busy;
            _refreshButton.IsEnabled = connected && !_busy;
            _accountLabel.Text = connected ? ActiveCalendarName + " · " + _calendar.AccountEmail : "";
            _accountLabel.ToolTip = _accountLabel.Text;
            _accountLabel.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
            int pending = _reminders.Count(item => item.PendingSync != CalendarSync.None);
            string pendingText = pending == 0 ? "" : pending == 1 ? "1 cambio pendiente" : pending + " cambios pendientes";
            string status = _calendarStatus;
            if (string.IsNullOrEmpty(status))
                status = _busy ? "Actualizando…" : pendingText;
            _agendaStatus.Text = status;
            _agendaStatus.ToolTip = status;
            _agendaStatus.Visibility = string.IsNullOrEmpty(status) ? Visibility.Collapsed : Visibility.Visible;

            _agendaItems.Children.Clear();
            if (!connected)
            {
                _agendaItems.Children.Add(AppTheme.Label("Conecta tu calendario para ver tus citas y horarios.",
                    13, AppTheme.Muted, FontWeights.Normal));
                return;
            }
            if (_events.Count == 0 && !_busy && string.IsNullOrEmpty(_calendarStatus))
            {
                _agendaItems.Children.Add(AppTheme.Label("No hay eventos para hoy.", 13, AppTheme.Muted, FontWeights.Normal));
                return;
            }
            foreach (CalendarEvent item in _events.OrderBy(entry => entry.AllDay ? 0 : 1).ThenBy(entry => entry.Start))
            {
                var surface = AppTheme.Surface(AppTheme.Card, 9, new Thickness(9, 8, 7, 8));
                surface.Margin = new Thickness(0, 0, 0, 7);
                var card = new DockPanel { LastChildFill = true };
                surface.Child = card;
                if (item.CanDelete)
                {
                    var delete = AppTheme.IconButton("\uE74D", "Quitar «" + item.Title + "» del calendario",
                        AppTheme.Rose, delegate { DeleteCalendarEvent(item); });
                    delete.Width = 27;
                    delete.IsEnabled = !_busy;
                    DockPanel.SetDock(delete, Dock.Right);
                    card.Children.Add(delete);
                }
                var labels = new StackPanel();
                string time = "Todo el día";
                if (!item.AllDay && item.Start.HasValue)
                {
                    time = item.Start.Value.ToLocalTime().ToString("HH:mm", AppTheme.Spanish);
                    if (item.End.HasValue)
                    {
                        DateTime end = item.End.Value.LocalDateTime;
                        time += " – " + end.ToString(end.Date == _agendaDay ? "HH:mm" : "d MMM HH:mm", AppTheme.Spanish);
                    }
                }
                labels.Children.Add(AppTheme.Label(time, 11, AppTheme.Cyan, FontWeights.SemiBold));
                var title = AppTheme.Label(item.Title, 13, AppTheme.Text, FontWeights.SemiBold);
                title.Margin = new Thickness(0, 2, 0, 0);
                labels.Children.Add(title);
                card.Children.Add(labels);
                _agendaItems.Children.Add(surface);
            }
        }
    }
}

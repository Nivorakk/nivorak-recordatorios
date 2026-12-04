using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Nivorak
{
    internal sealed class ReminderEditor : Window
    {
        private readonly TextBox _title;
        private readonly TextBox _notes;
        private readonly RadioButton[] _priorities = new RadioButton[3];
        private readonly CheckBox _schedule;
        private readonly DatePicker _date;
        private readonly TextBox _time;
        private readonly ComboBox _duration;
        private readonly TextBlock _error;
        private readonly Reminder _original;

        internal string ReminderTitle { get; private set; }
        internal string Notes { get; private set; }
        internal Priority Priority { get; private set; }
        internal DateTimeOffset? StartsAt { get; private set; }
        internal int DurationMinutes { get; private set; }
        internal bool DeleteRequested { get; private set; }

        internal ReminderEditor(Window owner, Reminder original, Priority defaultPriority, bool connected, string calendarName)
        {
            _original = original;
            Owner = owner;
            Title = original == null ? "Añadir recordatorio" : "Editar recordatorio";
            Width = 550;
            SizeToContent = SizeToContent.Height;
            MaxHeight = SystemParameters.WorkArea.Height - 30;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Background = AppTheme.Panel;
            Foreground = AppTheme.Text;
            FontFamily = AppTheme.Font;
            FontSize = 13;
            UseLayoutRounding = true;

            var layout = new StackPanel { Margin = new Thickness(25, 22, 25, 22) };
            layout.Children.Add(AppTheme.Label(Title, 25, AppTheme.Text, FontWeights.SemiBold));
            _title = AppTheme.Input(original == null ? "" : original.Title);
            _title.MaxLength = 160;
            AddField(layout, "Título", _title);

            _notes = AppTheme.Input(original == null ? "" : original.Notes);
            _notes.MaxLength = 4000;
            _notes.Height = 70;
            _notes.TextWrapping = TextWrapping.Wrap;
            _notes.AcceptsReturn = true;
            _notes.VerticalContentAlignment = VerticalAlignment.Top;
            _notes.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            AddField(layout, "Notas (opcional)", _notes);

            var priorities = new UniformGrid { Columns = 3 };
            foreach (Priority priority in Enum.GetValues(typeof(Priority)))
            {
                var option = new RadioButton
                {
                    Content = AppTheme.PriorityName(priority),
                    Foreground = AppTheme.PriorityColor(priority),
                    FontWeight = FontWeights.SemiBold,
                    GroupName = "Priority",
                    VerticalContentAlignment = VerticalAlignment.Center,
                    MinHeight = 31,
                    IsChecked = priority == (original == null ? defaultPriority : original.Priority)
                };
                _priorities[(int)priority] = option;
                priorities.Children.Add(option);
            }
            AddField(layout, "Prioridad", priorities);

            var calendarPanel = AppTheme.Surface(AppTheme.Header, 10, new Thickness(13, 11, 13, 11));
            calendarPanel.Margin = new Thickness(0, 12, 0, 0);
            var scheduleContent = new StackPanel();
            calendarPanel.Child = scheduleContent;
            _schedule = new CheckBox
            {
                Content = calendarName == null ? "Añadir al calendario" : "Añadir a " + calendarName,
                Foreground = AppTheme.Text,
                FontWeight = FontWeights.SemiBold,
                VerticalContentAlignment = VerticalAlignment.Center,
                IsChecked = original != null && original.StartsAt.HasValue &&
                    original.PendingSync != CalendarSync.Remove
            };
            scheduleContent.Children.Add(_schedule);
            var hint = AppTheme.Label("Se añadirá cuando conectes la cuenta de calendario.", 12, AppTheme.Muted, FontWeights.Normal);
            hint.Margin = new Thickness(0, 6, 0, 0);
            hint.Visibility = !connected && _schedule.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            scheduleContent.Children.Add(hint);

            DateTime defaultTime = DateTime.Now.AddHours(1);
            DateTime selectedTime = original != null && original.StartsAt.HasValue
                ? original.StartsAt.Value.LocalDateTime : defaultTime.AddMinutes(-defaultTime.Minute);
            _date = new DatePicker { SelectedDate = selectedTime.Date, MinHeight = 31 };
            _time = AppTheme.Input(selectedTime.ToString("HH:mm", CultureInfo.InvariantCulture));
            _time.MaxLength = 5;
            _duration = new ComboBox { Height = 34, VerticalContentAlignment = VerticalAlignment.Center };
            int duration = original == null || original.DurationMinutes < 1 ? 30 : original.DurationMinutes;
            var durations = new System.Collections.Generic.SortedSet<int> { 15, 30, 45, 60, 90, 120, duration };
            foreach (int minutes in durations)
                _duration.Items.Add(new ComboBoxItem { Content = minutes + " min", Tag = minutes, IsSelected = minutes == duration });

            var timing = new Grid();
            timing.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            timing.ColumnDefinitions.Add(new ColumnDefinition());
            timing.ColumnDefinitions.Add(new ColumnDefinition());
            AddTiming(timing, "Fecha", _date, 0);
            AddTiming(timing, "Hora (24 h)", _time, 1);
            AddTiming(timing, "Duración", _duration, 2);
            timing.Visibility = _schedule.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            scheduleContent.Children.Add(timing);
            _schedule.Checked += delegate
            {
                timing.Visibility = Visibility.Visible;
                hint.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
            };
            _schedule.Unchecked += delegate
            {
                timing.Visibility = Visibility.Collapsed;
                hint.Visibility = Visibility.Collapsed;
            };
            layout.Children.Add(calendarPanel);

            _error = AppTheme.Label("", 12, AppTheme.Rose, FontWeights.SemiBold);
            _error.Margin = new Thickness(0, 9, 0, 0);
            _error.Visibility = Visibility.Collapsed;
            layout.Children.Add(_error);

            var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 16, 0, 0) };
            var save = AppTheme.Button("Guardar recordatorio", AppTheme.Cyan, AppTheme.CyanInk, Save);
            save.IsDefault = true;
            footer.Children.Add(save);
            DockPanel.SetDock(save, Dock.Right);
            var cancel = AppTheme.Button("Cancelar", AppTheme.Card, AppTheme.Text, null);
            cancel.IsCancel = true;
            cancel.Margin = new Thickness(0, 0, 8, 0);
            footer.Children.Add(cancel);
            DockPanel.SetDock(cancel, Dock.Right);
            if (original != null)
            {
                var delete = AppTheme.Button("Eliminar", Brushes.Transparent, AppTheme.Rose, delegate
                {
                    DeleteRequested = true;
                    DialogResult = true;
                });
                footer.Children.Add(delete);
            }
            layout.Children.Add(footer);
            Content = AppTheme.Scroll(layout);
            Loaded += delegate { _title.Focus(); _title.SelectAll(); };
        }

        private static void AddField(Panel parent, string label, FrameworkElement input)
        {
            var caption = AppTheme.Label(label, 12, AppTheme.Muted, FontWeights.SemiBold);
            caption.Margin = new Thickness(0, 10, 0, 4);
            parent.Children.Add(caption);
            AutomationProperties.SetName(input, label);
            parent.Children.Add(input);
        }

        private static void AddTiming(Grid parent, string label, Control input, int column)
        {
            var field = new StackPanel { Margin = new Thickness(column == 0 ? 0 : 9, 0, 0, 0) };
            AddField(field, label, input);
            parent.Children.Add(field);
            Grid.SetColumn(field, column);
        }

        private void Save()
        {
            if (ReadInput()) DialogResult = true;
        }

        private bool ReadInput()
        {
            string title = _title.Text.Trim();
            if (title.Length == 0)
            {
                ShowError("Escribe un título para guardar el recordatorio.");
                _title.Focus();
                return false;
            }

            if (_schedule.IsChecked == true)
            {
                DateTime date;
                TimeSpan time;
                if (!DateTime.TryParse(_date.Text, AppTheme.Spanish, DateTimeStyles.None, out date) ||
                    !TimeSpan.TryParseExact(_time.Text.Trim(), new[] { @"hh\:mm", @"h\:mm" },
                        CultureInfo.InvariantCulture, out time) || time >= TimeSpan.FromDays(1))
                {
                    ShowError("Indica una fecha válida y la hora en formato HH:mm.");
                    return false;
                }

                DateTime wallTime = DateTime.SpecifyKind(date.Date + time, DateTimeKind.Unspecified);
                if (TimeZoneInfo.Local.IsInvalidTime(wallTime))
                {
                    ShowError("Esa hora no existe por el cambio de horario. Elige otra.");
                    return false;
                }

                TimeSpan offset = TimeZoneInfo.Local.GetUtcOffset(wallTime);
                if (_original != null && _original.StartsAt.HasValue &&
                    _original.StartsAt.Value.LocalDateTime == wallTime && TimeZoneInfo.Local.IsAmbiguousTime(wallTime))
                    offset = _original.StartsAt.Value.ToLocalTime().Offset;
                DurationMinutes = (int)((ComboBoxItem)_duration.SelectedItem).Tag;
                try
                {
                    StartsAt = new DateTimeOffset(wallTime, offset);
                    StartsAt.Value.AddMinutes(DurationMinutes);
                }
                catch (ArgumentOutOfRangeException)
                {
                    ShowError("Elige una fecha que permita guardar la duración completa.");
                    return false;
                }
            }
            else
            {
                StartsAt = null;
                DurationMinutes = 30;
            }

            ReminderTitle = title;
            Notes = _notes.Text.Trim();
            for (int i = 0; i < _priorities.Length; i++)
                if (_priorities[i].IsChecked == true) Priority = (Priority)i;
            _error.Visibility = Visibility.Collapsed;
            return true;
        }

        private void ShowError(string message)
        {
            _error.Text = message;
            _error.Visibility = Visibility.Visible;
        }

    }
}

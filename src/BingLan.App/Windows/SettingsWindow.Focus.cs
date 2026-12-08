using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BingLan.Core.Models;
using Button = System.Windows.Controls.Button;

namespace BingLan.App.Windows;

/// <summary>
/// The settings centre's timer section: the length boxes, adding, renaming and removing reminders,
/// the alert colour and the quiet window. Every handler only reads its own controls, calls
/// <see cref="FocusAssistantRules"/> and saves once — the rules are never re-implemented here.
/// </summary>
public partial class SettingsWindow : Window
{
    /// <summary>
    /// Duration boxes for the focus card. Parsed leniently: a half-typed number is simply
    /// ignored, and out-of-range values are clamped by <see cref="FocusAssistantRules"/>.
    /// </summary>
    private void FocusSetting_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingComponentEditor || _selectedComponentEntry?.Kind != DesktopComponentKind.FocusAssistant)
        {
            return;
        }

        var focus = _maintenance.FocusAssistant();
        var before = (focus.CountdownSeconds, focus.FocusMinutes, focus.ShortBreakMinutes,
            focus.LongBreakMinutes);

        if (double.TryParse(FocusCountdownMinutesEditor.Text.Trim(), out var countdownMinutes))
        {
            focus.CountdownSeconds = Math.Clamp(
                (int)Math.Round(countdownMinutes * 60d), 5, FocusAssistantRules.MaxCountdownSeconds);
            if (!focus.CountdownRunning)
            {
                focus.CountdownRemainingSeconds = focus.CountdownSeconds;
            }
        }
        if (int.TryParse(FocusMinutesEditor.Text.Trim(), out var focusMinutes))
        {
            focus.FocusMinutes = Math.Clamp(focusMinutes, 1, 180);
        }
        if (int.TryParse(ShortBreakMinutesEditor.Text.Trim(), out var shortBreakMinutes))
        {
            focus.ShortBreakMinutes = Math.Clamp(shortBreakMinutes, 1, 60);
        }
        if (int.TryParse(LongBreakMinutesEditor.Text.Trim(), out var longBreakMinutes))
        {
            focus.LongBreakMinutes = Math.Clamp(longBreakMinutes, 1, 120);
        }

        FocusAssistantRules.Normalize(focus, DateTimeOffset.Now);
        var after = (focus.CountdownSeconds, focus.FocusMinutes, focus.ShortBreakMinutes,
            focus.LongBreakMinutes);
        if (before == after)
        {
            return;
        }
        if (!focus.PhaseRunning)
        {
            focus.PhaseRemainingSeconds = FocusAssistantRules.PhaseSeconds(focus, focus.Phase);
        }
        _maintenance.SaveFocusAssistant();
        ComponentSettingsStatusText.Text = "已保存“计时”设置";
    }

    /// <summary>
    /// One editor line per repeating reminder: its name, its cycle in minutes and a delete button.
    /// The rows are built here rather than in XAML because the list length is up to the user.
    /// </summary>
    private void RebuildFocusReminderRows(FocusAssistantState focus)
    {
        FocusReminderList.Children.Clear();
        foreach (var reminder in focus.Reminders)
        {
            // One aligned line per reminder: name, interval, loop count, delete all sit on the same
            // baseline, and today's count is a line under them. The boxes live in their own grid so
            // the columns line up down the page; the count line stays outside that grid because a
            // wrapping TextBlock spanning auto-sized columns measures as one line and then gets
            // clipped by the row it was measured into.
            var boxes = new Grid();
            boxes.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            boxes.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            boxes.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            boxes.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameBox = new TextBox
            {
                Width = 170,
                Text = reminder.Name,
                Tag = $"name:{reminder.Id}",
                VerticalContentAlignment = VerticalAlignment.Center,
                // The state keeps names to 12 characters; stopping the typing here beats silently
                // trimming what the user sees.
                MaxLength = FocusAssistantRules.MaxReminderNameLength,
                ToolTip = "提醒的名字"
            };
            AutomationProperties.SetName(nameBox, $"提醒名称（{reminder.Name}）");
            nameBox.TextChanged += FocusReminderText_Changed;

            var everyLabel = new TextBlock
            {
                Text = "每",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
                Opacity = 0.7
            };

            var intervalBox = new TextBox
            {
                Width = 60,
                Margin = new Thickness(6, 0, 0, 0),
                Text = reminder.IntervalMinutes.ToString(),
                Tag = $"interval:{reminder.Id}",
                VerticalContentAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                ToolTip = $"每几分钟提醒一次（{FocusAssistantRules.MinIntervalMinutes}–{FocusAssistantRules.MaxIntervalMinutes}）"
            };
            AutomationProperties.SetName(intervalBox, $"提醒间隔分钟（{reminder.Name}）");
            intervalBox.TextChanged += FocusReminderText_Changed;
            // A clamped interval is written to the state, not the box; snap the box back to the
            // stored value once the user leaves it, so what is shown is what is saved.
            intervalBox.LostFocus += (_, _) =>
            {
                if (_loadingComponentEditor) return;
                var stored = focus.Reminders.Find(item =>
                    string.Equals(item.Id, reminder.Id, StringComparison.Ordinal));
                if (stored is not null) intervalBox.Text = stored.IntervalMinutes.ToString();
            };

            var minuteLabel = new TextBlock
            {
                Text = "分钟",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
                Opacity = 0.7
            };

            var intervalStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            intervalStack.Children.Add(everyLabel);
            intervalStack.Children.Add(intervalBox);
            intervalStack.Children.Add(minuteLabel);
            Grid.SetColumn(intervalStack, 1);

            var cyclingLabel = new TextBlock
            {
                Text = "循环",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(16, 0, 0, 0),
                Opacity = 0.7
            };

            var repeatBox = new TextBox
            {
                Width = 52,
                Margin = new Thickness(6, 0, 0, 0),
                Text = reminder.RepeatTimes.ToString(),
                Tag = $"repeat:{reminder.Id}",
                VerticalContentAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                ToolTip = "每天提醒几次；0 表示一直循环"
            };
            AutomationProperties.SetName(repeatBox, $"循环次数（{reminder.Name}）");
            repeatBox.TextChanged += FocusReminderText_Changed;
            // Same snap-back as the interval: the stored value is what the card actually uses.
            repeatBox.LostFocus += (_, _) =>
            {
                if (_loadingComponentEditor) return;
                var stored = focus.Reminders.Find(item =>
                    string.Equals(item.Id, reminder.Id, StringComparison.Ordinal));
                if (stored is not null) repeatBox.Text = stored.RepeatTimes.ToString();
            };

            var timesLabel = new TextBlock
            {
                Text = "次",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
                Opacity = 0.7
            };

            var loopStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            loopStack.Children.Add(cyclingLabel);
            loopStack.Children.Add(repeatBox);
            loopStack.Children.Add(timesLabel);
            Grid.SetColumn(loopStack, 2);

            var remove = new Button
            {
                Content = "删除",
                Margin = new Thickness(16, 0, 0, 0),
                Padding = new Thickness(10, 3, 10, 3),
                Tag = reminder.Id,
                VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = focus.Reminders.Count > 1
            };
            AutomationProperties.SetName(remove, $"删除提醒（{reminder.Name}）");
            remove.Click += FocusReminderRemove_Click;
            Grid.SetColumn(remove, 3);

            var countLabel = new TextBlock
            {
                Text = reminder.RepeatTimes > 0
                    ? $"今日已提醒 {reminder.FiredToday}/{reminder.RepeatTimes} 次"
                    : $"今日 {reminder.TodayCount} 次 · 循环填 0 表示不限",
                Margin = new Thickness(0, 6, 0, 0),
                Opacity = 0.55,
                TextWrapping = TextWrapping.Wrap
            };
            // Same size as the row's own description line, so the count reads as a note under the boxes.
            if (TryFindResource("CaptionStyle") is Style captionStyle)
            {
                countLabel.Style = captionStyle;
                countLabel.Opacity = 0.55;
            }

            boxes.Children.Add(nameBox);
            boxes.Children.Add(intervalStack);
            boxes.Children.Add(loopStack);
            boxes.Children.Add(remove);

            var row = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            row.Children.Add(boxes);
            row.Children.Add(countLabel);
            FocusReminderList.Children.Add(row);
        }

        FocusReminderAddButton.IsEnabled = focus.Reminders.Count < FocusAssistantRules.MaxReminders;
    }

    private void FocusReminderText_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loadingComponentEditor
            || _selectedComponentEntry?.Kind != DesktopComponentKind.FocusAssistant
            || sender is not TextBox { Tag: string tag } box)
        {
            return;
        }

        var separator = tag.IndexOf(':');
        if (separator <= 0) return;
        var field = tag[..separator];
        var id = tag[(separator + 1)..];

        var focus = _maintenance.FocusAssistant();
        var reminder = focus.Reminders.Find(item => string.Equals(item.Id, id, StringComparison.Ordinal));
        if (reminder is null) return;

        if (field == "name")
        {
            reminder.Name = box.Text;
        }
        else if (field == "repeat")
        {
            if (!int.TryParse(box.Text.Trim(), out var times)) return;
            // Typing a smaller loop than today's count ends today's loop; Normalize clears the
            // due instant for a used-up loop, so settings never has to touch the schedule itself.
            reminder.RepeatTimes = Math.Clamp(times, 0, FocusAssistantRules.MaxRepeatTimes);
        }
        else if (int.TryParse(box.Text.Trim(), out var minutes))
        {
            reminder.IntervalMinutes = Math.Clamp(minutes, FocusAssistantRules.MinIntervalMinutes,
                FocusAssistantRules.MaxIntervalMinutes);
        }
        else
        {
            return;
        }

        FocusAssistantRules.Normalize(focus, DateTimeOffset.Now);
        _maintenance.SaveFocusAssistant();
        ComponentSettingsStatusText.Text = "已保存“循环提醒”设置";

        // The screen-reader labels are written when the row is built; keep them in step with the
        // name that was just typed so the row can still be found by its current name. The row now
        // holds two lines of boxes, so the whole row is searched rather than the line the box is on.
        UpdateFocusReminderRowNames(reminder);
    }

    private void UpdateFocusReminderRowNames(FocusReminder reminder)
    {
        foreach (var row in FocusReminderList.Children.OfType<Panel>())
        {
            var boxes = CollectTextBoxes(row).ToList();
            var ownsRow = boxes.Any(box => box.Tag is string tag
                && tag.EndsWith(reminder.Id, StringComparison.Ordinal));
            if (!ownsRow) continue;

            foreach (var box in boxes)
            {
                if (box.Tag is not string tag) continue;
                AutomationProperties.SetName(box, tag switch
                {
                    var value when value.StartsWith("interval:", StringComparison.Ordinal) => $"提醒间隔分钟（{reminder.Name}）",
                    var value when value.StartsWith("repeat:", StringComparison.Ordinal) => $"循环次数（{reminder.Name}）",
                    _ => $"提醒名称（{reminder.Name}）"
                });
            }
            return;
        }
    }

    /// <summary>Every TextBox inside one reminder row, however deeply nested.</summary>
    private static IEnumerable<TextBox> CollectTextBoxes(DependencyObject parent)
    {
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, index);
            if (child is TextBox box)
            {
                yield return box;
                continue;
            }
            foreach (var nested in CollectTextBoxes(child))
            {
                yield return nested;
            }
        }
    }

    /// <summary>
    /// Writes one kind of usage log to a CSV the user picks. Each of the three timers exports on
    /// its own so a record can be handed on without the other two mixed in.
    /// </summary>
    private void FocusExport_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry?.Kind != DesktopComponentKind.FocusAssistant
            || sender is not Button { Tag: string tag })
        {
            return;
        }

        var kind = tag switch
        {
            "Pomodoro" => FocusUsageKind.Pomodoro,
            "Reminder" => FocusUsageKind.Reminder,
            _ => FocusUsageKind.Countdown
        };
        var focus = _maintenance.FocusAssistant();
        var label = FocusUsageRules.KindLabel(kind);
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = $"导出{label}使用记录",
            Filter = "CSV 表格 (*.csv)|*.csv",
            InitialDirectory = Directory.Exists(desktop) ? desktop : string.Empty,
            FileName = $"计时-{label}记录-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            DefaultExt = ".csv",
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            // A BOM keeps Excel from reading the Chinese columns as mojibake.
            File.WriteAllText(dialog.FileName, FocusUsageRules.ToCsv(focus, kind), new System.Text.UTF8Encoding(true));
            var rows = FocusUsageRules.Count(focus, kind);
            FocusExportStatusText.Text = rows == 0
                ? $"已导出 {Path.GetFileName(dialog.FileName)}，目前还没有{label}记录。"
                : $"已导出 {rows} 条{label}记录到 {Path.GetFileName(dialog.FileName)}。";
            FocusExportStatusText.Visibility = Visibility.Visible;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            FocusExportStatusText.Text = $"导出失败：{exception.Message}";
            FocusExportStatusText.Visibility = Visibility.Visible;
        }
    }

    /// <summary>
    /// Every "time is up" option on this page edits the same component, so the guard and the save
    /// live in one place instead of being repeated by each checkbox.
    /// </summary>
    private bool TryEditFocusAlert(out FocusAssistantState focus)
    {
        focus = null!;
        if (_loadingComponentEditor || _selectedComponentEntry?.Kind != DesktopComponentKind.FocusAssistant)
        {
            return false;
        }
        focus = _maintenance.FocusAssistant();
        return true;
    }

    private void SaveFocusAlertEdit(string status)
    {
        _maintenance.SaveFocusAssistant();
        ComponentSettingsStatusText.Text = status;
    }

    private void FocusAlertSound_Changed(object sender, RoutedEventArgs e)
    {
        if (!TryEditFocusAlert(out var focus)) return;
        focus.AlertSound = FocusAlertSoundCheckBox.IsChecked == true;
        SaveFocusAlertEdit(focus.AlertSound ? "已开启时间到提示音" : "已关闭时间到提示音");
    }

    private void FocusAlertColor_Click(object sender, RoutedEventArgs e)
    {
        if (!TryEditFocusAlert(out var focus)) return;
        if (sender is not FrameworkElement { Tag: string key }) return;

        focus.AlertGlowColor = FocusAlertPalette.Normalize(key);
        SaveFocusAlertEdit($"闪光颜色：{FocusAlertPalette.Label(focus.AlertGlowColor)}");
        UpdateFocusAlertSwatches(focus.AlertGlowColor);
    }

    /// <summary>
    /// Draws the selected ring around one colour dot. The ring uses the row's own text colour so it
    /// stays visible on both the light and the dark settings surface.
    /// </summary>
    private void UpdateFocusAlertSwatches(string key)
    {
        foreach (var (swatchKey, dot) in FocusAlertSwatchDots())
        {
            var selected = swatchKey == key;
            dot.BorderBrush = selected ? FocusAlertColorRow.Foreground : Brushes.Transparent;
            dot.BorderThickness = selected ? new Thickness(2d) : new Thickness(0d);
        }
    }

    private IEnumerable<(string Key, Border Dot)> FocusAlertSwatchDots()
    {
        yield return ("red", FocusSwatchDotRed);
        yield return ("orange", FocusSwatchDotOrange);
        yield return ("yellow", FocusSwatchDotYellow);
        yield return ("green", FocusSwatchDotGreen);
        yield return ("cyan", FocusSwatchDotCyan);
        yield return ("blue", FocusSwatchDotBlue);
        yield return ("purple", FocusSwatchDotPurple);
        yield return ("white", FocusSwatchDotWhite);
    }

    private void FocusAlertGlow_Changed(object sender, RoutedEventArgs e)
    {
        if (!TryEditFocusAlert(out var focus)) return;
        focus.AlertGlow = FocusAlertGlowCheckBox.IsChecked == true;
        SaveFocusAlertEdit(focus.AlertGlow ? "时间到会闪卡片边缘" : "时间到不再闪卡片边缘");
    }

    private void FocusAlertTopMost_Changed(object sender, RoutedEventArgs e)
    {
        if (!TryEditFocusAlert(out var focus)) return;
        focus.AlertTopMost = FocusAlertTopMostCheckBox.IsChecked == true;
        SaveFocusAlertEdit(focus.AlertTopMost ? "时间到会把卡片临时提到最前面" : "时间到不改变卡片层级");
    }

    private void FocusQuietHours_Changed(object sender, RoutedEventArgs e)
    {
        if (!TryEditFocusAlert(out var focus)) return;
        focus.QuietHoursEnabled = FocusQuietHoursCheckBox.IsChecked == true;
        // Switching it on re-lays every reminder's next due instant, so a reminder that is already
        // sitting inside tonight's window parks until it is started by hand tomorrow.
        foreach (var reminder in focus.Reminders.Where(item => !item.Paused))
        {
            FocusAssistantRules.ScheduleNext(focus, reminder, DateTimeOffset.Now);
        }
        SaveFocusAlertEdit(focus.QuietHoursEnabled
            ? "已开启静默时间：22:00–08:00 不提醒"
            : "已关闭静默时间：按间隔一直提醒");
    }

    private void FocusReminderAdd_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry?.Kind != DesktopComponentKind.FocusAssistant) return;
        var focus = _maintenance.FocusAssistant();
        if (focus.Reminders.Count >= FocusAssistantRules.MaxReminders) return;
        FocusAssistantRules.AddReminder(focus, DateTimeOffset.Now);
        FocusAssistantRules.Normalize(focus, DateTimeOffset.Now);
        _maintenance.SaveFocusAssistant();
        ReloadFocusReminderRows(focus);
        ComponentSettingsStatusText.Text = "已添加一个循环提醒";
    }

    private void FocusReminderRemove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }
            || _selectedComponentEntry?.Kind != DesktopComponentKind.FocusAssistant)
        {
            return;
        }

        var focus = _maintenance.FocusAssistant();
        FocusAssistantRules.RemoveReminder(focus, DateTimeOffset.Now, id);
        FocusAssistantRules.Normalize(focus, DateTimeOffset.Now);
        _maintenance.SaveFocusAssistant();
        ReloadFocusReminderRows(focus);
        ComponentSettingsStatusText.Text = "已删除该循环提醒";
    }

    private void ReloadFocusReminderRows(FocusAssistantState focus)
    {
        _loadingComponentEditor = true;
        try
        {
            RebuildFocusReminderRows(focus);
        }
        finally
        {
            _loadingComponentEditor = false;
        }
    }
}

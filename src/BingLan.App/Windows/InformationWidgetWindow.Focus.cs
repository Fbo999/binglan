using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using BingLan.Core.Models;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Grid = System.Windows.Controls.Grid;

namespace BingLan.App.Windows;

/// <summary>
/// The focus card's half of this window: one render and one click path shared by the countdown,
/// the pomodoro cycle and the repeating reminders. The once-a-second tick only advances the clocks
/// and repaints; scheduling, settlement, pausing and undo all belong to
/// <see cref="FocusAssistantRules"/>, so this file never decides what a state means.
/// </summary>
public partial class InformationWidgetWindow : WidgetWindowBase
{
    // ---- 专注计时卡片 ----

    /// <summary>Whether this window paints the focus card, mirroring <see cref="ShowsPeripheralBatteryCard"/>.</summary>
    internal bool ShowsFocusAssistantCard => FocusAssistantCard?.Visibility == Visibility.Visible;

    private void OnFocusTick(object? sender, EventArgs e)
    {
        if (!IsLoaded)
        {
            _focusTimer.Stop();
            return;
        }
        // The schedule advances whether or not the card is on screen: a reminder that comes due
        // while the card is hidden still books its firing and restarts its cycle instead of
        // waking up stale when the card returns.
        if (AdvanceFocusClocks(DateTimeOffset.Now))
        {
            _requestSave?.Invoke();
        }
        if (!ShowsFocusAssistantCard)
        {
            return;
        }
        CommitFocusEditorsIfFocusLeft();
        UpdateFocusView();
    }

    /// <summary>
    /// Moves any finished timer on and reports whether a reminder fired. Called once a second and
    /// again whenever the card is shown, so a countdown that elapsed while the card was hidden
    /// still lands in the right state the moment it comes back.
    /// </summary>
    private bool AdvanceFocusClocks(DateTimeOffset now)
    {
        if (_focus is not { } focus) return false;
        // The per-second path stays cheap: roll the day and fill in a missing schedule, then let the
        // due checks below do the work. The full repair pass runs on load and on every edit instead.
        FocusAssistantRules.Tick(focus, now);

        var changed = false;
        var reminder = false;

        if (focus.CountdownRunning && FocusAssistantRules.CountdownRemaining(focus, now) <= 0)
        {
            FocusAssistantRules.CompleteCountdown(focus, now);
            reminder = true;
        }

        if (focus.PhaseRunning && FocusAssistantRules.PhaseRemaining(focus, now) <= 0)
        {
            FocusAssistantRules.AdvancePhase(focus, now);
            reminder = true;
        }

        foreach (var item in focus.Reminders)
        {
            if (!FocusAssistantRules.IsReminderDue(focus, item, now)) continue;
            // Counts the firing against the day's loop; once the count is used up the reminder
            // stays quiet until midnight instead of rescheduling itself.
            FocusAssistantRules.FireReminder(focus, item, now);
            reminder = true;
        }

        if (reminder)
        {
            StartFocusAlert(focus, now);
            changed = true;
        }
        else if (_focusAlertLifted && now >= _focusAlertLiftUntil)
        {
            ReleaseFocusAlertLift();
        }
        return changed;
    }

    /// <summary>
    /// Turns the card's "time is up" state on: an endless breath until the user acknowledges it, a
    /// short chime when the setting is on. Never a system toast and never a focus steal.
    /// </summary>
    private void StartFocusAlert(FocusAssistantState focus, DateTimeOffset now)
    {
        _focusAlert = true;
        _focusAlertStartedAt = now;
        // A hidden card has nothing to lift or pulse; the firing is already booked in the state.
        if (!ShowsFocusAssistantCard)
        {
            return;
        }
        if (focus.AlertTopMost)
        {
            // Eight seconds is long enough to notice and short enough not to sit on top of
            // whatever the user is doing; the first touch of the card ends it early.
            _focusAlertLifted = true;
            _focusAlertLiftUntil = now + TimeSpan.FromSeconds(8d);
            FocusAlertLiftRequested?.Invoke(true);
        }
        if (focus.AlertSound)
        {
            // Five beeps at full scale, so the alert is audible over a game or a fan.
            FocusAlertTone.Play();
        }
    }

    /// <summary>Drops the alert's temporary z-order lift, if it is still up.</summary>
    private void ReleaseFocusAlertLift()
    {
        if (!_focusAlertLifted) return;
        _focusAlertLifted = false;
        _focusAlertLiftUntil = DateTimeOffset.MinValue;
        FocusAlertLiftRequested?.Invoke(false);
    }

    /// <summary>Called from any card action: the user has seen it, stop breathing.</summary>
    private void AcknowledgeFocusAlert()
    {
        if (!_focusAlert) return;
        _focusAlert = false;
        ReleaseFocusAlertLift();
        UpdateFocusAlert(DateTimeOffset.Now);
    }

    /// <summary>
    /// One render pass for the card: heading, tabs, ring, buttons and the mode-specific block.
    /// The once-a-second tick, a click and a resize all end up here, so there is exactly one place
    /// that decides what the card looks like.
    /// </summary>
    private void UpdateFocusView()
    {
        if (_focus is not { } focus) return;
        var now = DateTimeOffset.Now;

        UpdateFocusAlert(now);

        var mode = focus.Mode;
        // The heading names the card itself; which timer is showing is the tabs' job.
        FocusAssistantTitleText.Text = "计时";
        FocusCountdownTab.Opacity = mode == FocusCardMode.Countdown ? 1d : 0.55d;
        FocusPomodoroTab.Opacity = mode == FocusCardMode.Pomodoro ? 1d : 0.55d;
        FocusReminderTab.Opacity = mode == FocusCardMode.Reminder ? 1d : 0.55d;
        // Only the reminder tab pages through entries; every other mode must clear it, or the
        // arrows keep stealing room from the task line.
        FocusReminderPager.Visibility = Visibility.Collapsed;

        // "再次" only makes sense once there is something to run again. Decided before the layout
        // pass so the ring already knows a second button row may be needed.
        FocusRepeatButton.Visibility = CanRepeat(focus, now) ? Visibility.Visible : Visibility.Collapsed;

        // A plain countdown has no third action, so "暂停" leaves the row. On a reminder it stays:
        // pressing it again is how the user reaches the three-press "close this reminder?" question.
        FocusTertiaryButton.Visibility = mode == FocusCardMode.Countdown
            && FocusRepeatButton.Visibility != Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;

        // Everything inside the card is measured from its own box, so dragging the card bigger
        // grows the ring, the type and the buttons with it instead of leaving a hole.
        ApplyFocusLayout();
        // Placement runs after the layout: it reuses the gap that pass just computed.
        ApplyFocusButtonPlacement();

        UpdateFocusEditableAffordances(mode);

        switch (mode)
        {
            case FocusCardMode.Countdown:
                UpdateCountdownView(focus, now);
                break;
            case FocusCardMode.Pomodoro:
                UpdatePomodoroView(focus, now);
                break;
            default:
                UpdateReminderView(focus, now);
                break;
        }

        ApplyFocusButtonLook();
    }

    /// <summary>
    /// The "时间到" state: accent hint line, a thicker ring, and — for the first few minutes — a
    /// slow breath on the card's glow, the ring and the digits. The breath stops before it becomes
    /// wallpaper; the hint line stays until the user touches the card.
    /// </summary>
    private void UpdateFocusAlert(DateTimeOffset now)
    {
        var alerting = _focusAlert;
        var breathing = alerting
            && (_focus?.AlertGlow ?? true)
            && now - _focusAlertStartedAt < TimeSpan.FromMinutes(5d);

        SetText(FocusHintText, alerting ? "时间到" : string.Empty);
        if (_focusHintAlerting != alerting)
        {
            _focusHintAlerting = alerting;
            FocusHintText.FontWeight = alerting ? FontWeights.SemiBold : FontWeights.Normal;
            FocusHintText.Foreground = alerting
                ? GetComponentTextBrush(_experience.GetComponent(DesktopComponentKind.FocusAssistant))
                : WidgetSecondaryTextBrush;
            // The ring thickens while a timer is live; it is the card's only "shout". The arc's
            // radius is measured from the stroke, so the geometry has to be rebuilt once.
            FocusDialArc.StrokeThickness = _focusRingStroke + (alerting ? 2d : 0d);
            _focusRingPercent = double.NaN;
        }

        SetFocusBreathing(breathing);
    }

    /// <summary>
    /// One shared pulse for the three things that should read as a single heartbeat: the card's
    /// inner glow, the ring and the dial digits. Starting the same storyboard again is a no-op.
    /// </summary>
    private void SetFocusBreathing(bool breathing)
    {
        if (_focusBreathing == breathing) return;
        _focusBreathing = breathing;

        if (breathing)
        {
            var easing = new SineEase { EasingMode = EasingMode.EaseInOut };
            // The rim does the shouting: fully off to fully on.
            var rim = new DoubleAnimation(0d, 1d, TimeSpan.FromMilliseconds(1100d))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = easing
            };
            FocusAlertGlow.BeginAnimation(OpacityProperty, rim);

            // Text only dips; it stays readable, because the user still reads the time when they
            // come back to the card.
            var fade = new DoubleAnimation(0.62d, 1d, TimeSpan.FromMilliseconds(1100d))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            FocusDialArc.BeginAnimation(OpacityProperty, fade);
            FocusDialTime.BeginAnimation(OpacityProperty, fade);
            FocusHintText.BeginAnimation(OpacityProperty, fade);

            var grow = new DoubleAnimation(1d, 1.05d, TimeSpan.FromMilliseconds(1100d))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            FocusDialScale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            FocusDialScale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            return;
        }

        foreach (var element in new FrameworkElement[] { FocusAlertGlow, FocusDialArc, FocusDialTime, FocusHintText })
        {
            element.BeginAnimation(OpacityProperty, null);
        }
        FocusDialScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        FocusDialScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        FocusDialScale.ScaleX = 1d;
        FocusDialScale.ScaleY = 1d;
        // Glow returns to invisible, the rest to fully painted.
        FocusAlertGlow.Opacity = 0d;
        FocusDialArc.Opacity = 1d;
        FocusDialTime.Opacity = 1d;
        FocusHintText.Opacity = 1d;
    }

    /// <summary>True when the current mode has something to start over from zero.</summary>
    private static bool CanRepeat(FocusAssistantState focus, DateTimeOffset now) => focus.Mode switch
    {
        // A plain countdown has no loop: when it ends, "重置" is the way to go again, so the extra
        // "再次" button would only repeat it.
        FocusCardMode.Countdown => false,
        FocusCardMode.Pomodoro => focus.Phase != PomodoroPhase.Focus
            || (!focus.PhaseRunning
                && FocusAssistantRules.PhaseRemaining(focus, now)
                < FocusAssistantRules.PhaseSeconds(focus, PomodoroPhase.Focus)),
        // A reminder whose day's loop ran out can be started over, like a finished timer.
        FocusCardMode.Reminder => FocusAssistantRules.ActiveReminder(focus) is { } reminder
            && !reminder.Paused
            && FocusAssistantRules.IsReminderExhausted(reminder),
        _ => false
    };

    /// <summary>
    /// Only the countdown can be re-timed from the ring, and only the two timers carry a task name
    /// the user can click; the reminder tab leaves both as plain read-only text.
    /// </summary>
    private void UpdateFocusEditableAffordances(FocusCardMode mode)
    {
        var lengthEditable = mode == FocusCardMode.Countdown;
        FocusDialTime.Cursor = lengthEditable ? Cursors.Hand : Cursors.Arrow;
        FocusDialTime.ToolTip = lengthEditable ? "点击修改倒计时时长" : null;
        FocusDialTime.Focusable = lengthEditable;
        FocusDialTime.IsHitTestVisible = lengthEditable;
        AutomationProperties.SetName(FocusDialTime, lengthEditable ? "倒计时时间，点击修改时长" : "剩余时间");

        var taskEditable = mode != FocusCardMode.Reminder;
        FocusPrimaryText.Cursor = taskEditable ? Cursors.Hand : Cursors.Arrow;
        FocusPrimaryText.ToolTip = taskEditable
            ? (mode == FocusCardMode.Countdown ? "点击给这次倒计时起个名字" : "点击修改任务名")
            : null;
        FocusPrimaryText.Focusable = taskEditable;
        FocusPrimaryText.IsHitTestVisible = taskEditable;
        AutomationProperties.SetName(FocusPrimaryText, taskEditable
            ? (mode == FocusCardMode.Countdown ? "本次倒计时名称，点击修改" : "本次专注任务，点击修改")
            : "当前状态");
    }

    /// <summary>
    /// Draws the ring. Geometry is only rebuilt when the ring actually moved by a visible amount:
    /// a countdown advances ~0.07% a second, and a fresh PathGeometry every tick for a sub-pixel
    /// change is pure allocation.
    /// </summary>
    private void SetFocusRing(double percent)
    {
        var rounded = Math.Round(percent * 2d) / 2d;
        if (rounded == _focusRingPercent) return;
        _focusRingPercent = rounded;
        FocusDialArc.Data = rounded > 0.2d
            ? RingArcGeometry(FocusDial.Width, _focusRingStroke, rounded)
            : null;
    }

    /// <summary>The big time inside the ring; kept here so the font can follow its length.</summary>
    private void SetDialText(string text)
    {
        var value = text ?? string.Empty;
        if (!string.Equals(_dialText, value, StringComparison.Ordinal))
        {
            _dialText = value;
            FocusDialTime.Content = value;
            ApplyDialFont(FocusDial.Width);
        }
    }

    /// <summary>Assigns only when different, so the once-a-second pass does not invalidate layout.</summary>
    private static void SetText(TextBlock block, string value)
    {
        if (!string.Equals(block.Text, value, StringComparison.Ordinal)) block.Text = value;
    }

    private static void SetContent(ContentControl control, string value)
    {
        if (control.Content is not string current || !string.Equals(current, value, StringComparison.Ordinal))
        {
            control.Content = value;
        }
    }

    /// <summary>
    /// A long clock ("10:00:00", eight characters) would otherwise spill over the ring: shrink the
    /// type once the text needs more room than five monospaced characters take.
    /// </summary>
    private void ApplyDialFont(double ring)
    {
        var width = ring > 0 ? ring : 96d;
        var dialFont = Math.Clamp(width * 0.26d, 14d, 52d);
        var length = Math.Max(1, _dialText.Length);
        if (length > 5)
        {
            dialFont = Math.Max(12d, dialFont * 5d / length);
        }
        FocusDialTime.FontSize = dialFont;
        FocusDialTimeEditor.FontSize = dialFont;
    }

    private void UpdateCountdownView(FocusAssistantState focus, DateTimeOffset now)
    {
        var remaining = FocusAssistantRules.CountdownRemaining(focus, now);
        var total = Math.Max(1, focus.CountdownSeconds);
        SetDialText(FocusAssistantRules.FormatClock(remaining));
        SetFocusRing(100d * FocusAssistantRules.Progress(remaining, total));

        SetContent(FocusPrimaryText, string.IsNullOrWhiteSpace(focus.CountdownTaskName)
            ? "未命名倒计时"
            : focus.CountdownTaskName.Trim());
        SetText(FocusSecondaryText, focus.CountdownRunning
            ? "进行中 · 点击暂停"
            : remaining <= 0
                ? "已结束"
                : remaining >= focus.CountdownSeconds ? "未开始" : "已暂停");
        SetContent(FocusPrimaryButton, focus.CountdownRunning ? "暂停" : "开始");
        SetContent(FocusSecondaryButton, "重置");
    }

    private void UpdatePomodoroView(FocusAssistantState focus, DateTimeOffset now)
    {
        var remaining = FocusAssistantRules.PhaseRemaining(focus, now);
        var total = Math.Max(1, FocusAssistantRules.PhaseSeconds(focus, focus.Phase));
        SetDialText(FocusAssistantRules.FormatClock(remaining));
        SetFocusRing(100d * FocusAssistantRules.Progress(remaining, total));

        var name = string.IsNullOrWhiteSpace(focus.TaskName) ? "未命名专注" : focus.TaskName.Trim();
        SetContent(FocusPrimaryText, $"{FocusAssistantRules.PhaseName(focus.Phase)} · {name}");
        var round = Math.Min(focus.CompletedInCycle + 1, focus.LongBreakEvery);
        var rounds = $"第 {round}/{focus.LongBreakEvery} 轮";
        // A narrow card keeps only the round; the daily tally needs the full width.
        SetText(FocusSecondaryText, _focusCompact
            ? rounds
            : rounds + $" · 今日 {focus.TodayPomodoros} 个 · {focus.TodayFocusMinutes} 分钟");
        SetContent(FocusPrimaryButton, focus.PhaseRunning ? "暂停" : "开始");
        SetContent(FocusSecondaryButton, "重置本轮");
        SetContent(FocusTertiaryButton, "跳过");
        FocusTertiaryButton.IsEnabled = true;
    }

    private void UpdateReminderView(FocusAssistantState focus, DateTimeOffset now)
    {
        var item = FocusAssistantRules.ActiveReminder(focus);
        var intervalSeconds = Math.Max(1, (item?.IntervalMinutes ?? 45) * 60);
        var exhausted = item is not null && FocusAssistantRules.IsReminderExhausted(item);
        // Parked after a night in the quiet window (or on a fresh day): nothing runs until the card
        // is clicked, so the dial says so instead of showing a countdown nobody started.
        var awaiting = item?.AwaitingStart == true && !exhausted;
        var remaining = item?.NextAt is { } due && !item.Paused
            ? Math.Max(0, (int)Math.Ceiling((due - now).TotalSeconds))
            : 0;
        SetDialText(item is null || item.Paused
            ? "暂停"
            : exhausted
                ? "完成"
                : awaiting
                    ? "待开始"
                    : item.NextAt is null
                        ? "--:--"
                        : FocusAssistantRules.FormatClock(remaining));
        SetFocusRing(item is null || item.Paused || item.NextAt is null
            ? 0d
            : 100d * FocusAssistantRules.Progress(remaining, intervalSeconds));

        SetContent(FocusPrimaryText, item?.Name ?? "提醒");
        var many = focus.Reminders.Count > 1;
        FocusReminderPager.Visibility = many ? Visibility.Visible : Visibility.Collapsed;
        SetText(FocusReminderIndexText, many
            ? $"{Math.Clamp(focus.ActiveReminderIndex, 0, focus.Reminders.Count - 1) + 1}/{focus.Reminders.Count}"
            : string.Empty);
        string secondary;
        if (item is null)
        {
            secondary = "在设置里添加提醒";
        }
        else if (item.Paused)
        {
            secondary = $"已暂停 · 每 {item.IntervalMinutes} 分钟";
        }
        else if (exhausted)
        {
            // The last firing of the day still hangs in the air while the loop is used up, so the
            // pending stamp has to be shown here too; otherwise "明天继续" would hide a reminder
            // that is still waiting for its check-in.
            var pending = item.PendingAt is { } pendingAt ? $"未打卡 {pendingAt:HH:mm} · " : string.Empty;
            secondary = _focusCompact
                ? pending + "明天继续"
                : pending + $"今日已提醒 {item.RepeatTimes} 次 · 打卡 {item.TodayCount} 次 · 明天继续";
        }
        else if (awaiting)
        {
            secondary = _focusCompact
                ? $"待开始 · 每 {item.IntervalMinutes} 分钟"
                : $"点开始后每 {item.IntervalMinutes} 分钟提醒";
        }
        else
        {
            var next = item.NextAt is { } nextAt
                ? $"下次 {nextAt:HH:mm}"
                : $"每 {item.IntervalMinutes} 分钟";
            // A firing still waiting for its check-in stays on screen, so a reminder that went off
            // while the card was covered does not read as a silent blip. The check-in total rides
            // along as well: otherwise an early check-in moves the clock but leaves the line
            // looking untouched.
            var pending = item.PendingAt is { } pendingAt ? $"未打卡 {pendingAt:HH:mm} · " : string.Empty;
            var counts = item.RepeatTimes > 0
                ? $"提醒 {item.FiredToday}/{item.RepeatTimes} · 打卡 {item.TodayCount}"
                : $"打卡 {item.TodayCount} 次";
            secondary = _focusCompact ? pending + next : pending + next + " · " + counts;
        }
        SetText(FocusSecondaryText, secondary);
        // A paused loop is brought back by the main button, so it says what the click will do; the
        // pause toggle has left the row already (see UpdateFocusView).
        var paused = item?.Paused == true;
        SetContent(FocusPrimaryButton, paused ? "恢复" : awaiting ? "开始" : "打卡");
        SetContent(FocusSecondaryButton, "撤销");
        SetContent(FocusTertiaryButton, "暂停");
    }

    private void FocusRepeat_Click(object sender, RoutedEventArgs e)
    {
        if (_focus is not { } focus) return;
        AcknowledgeFocusAlert();
        var now = DateTimeOffset.Now;
        if (focus.Mode == FocusCardMode.Pomodoro)
        {
            FocusAssistantRules.StartFreshFocus(focus, now);
        }
        else if (FocusAssistantRules.ActiveReminder(focus) is { } reminder)
        {
            FocusAssistantRules.RestartReminder(focus, reminder, now);
        }
        else
        {
            return;
        }
        CommitFocusChange();
    }

    private void CommitFocusChange()
    {
        UpdateFocusView();
        _requestSave?.Invoke();
    }

    /// <summary>
    /// Gives the action buttons a lit-from-above glass body instead of a flat outline: a faint
    /// vertical gradient drawn from the card's own text colour (so it works on light and dark
    /// glass), a slightly stronger top edge and a soft shadow underneath.
    /// </summary>
    private void ApplyFocusButtonLook()
    {
        if (_focus is null) return;
        if (GetComponentTextBrush(_experience.GetComponent(DesktopComponentKind.FocusAssistant)) is not SolidColorBrush ink
            || ink.Color.A == 0)
        {
            return;
        }

        var color = ink.Color;
        // The alert glow has a colour of its own so that "finished" never looks like any other
        // state on the card; the user picks which one in settings.
        ApplyFocusAlertGlow(FocusAlertPalette.Resolve(_focus.AlertGlowColor));

        // Same tab, same ink: the brushes on the card are already right.
        var look = (_focus.Mode, color);
        if (_focusLook == look) return;
        _focusLook = look;

        // The current tab reads as a small inset chip, the other two stay flat text.
        void StyleTab(Button tab, bool active, Thickness margin)
        {
            tab.Background = active ? FocusButtonGradient(color, 0.18d) : Brushes.Transparent;
            tab.BorderBrush = active ? AlphaBrush(color, 0.28d) : Brushes.Transparent;
            tab.BorderThickness = active ? new Thickness(1) : new Thickness(0);
            tab.Padding = active ? new Thickness(8, 0, 8, 0) : new Thickness(5, 0, 5, 0);
            tab.Margin = margin;
        }

        StyleTab(FocusCountdownTab, _focus.Mode == FocusCardMode.Countdown, new Thickness(0));
        StyleTab(FocusPomodoroTab, _focus.Mode == FocusCardMode.Pomodoro, new Thickness(2, 0, 0, 0));
        StyleTab(FocusReminderTab, _focus.Mode == FocusCardMode.Reminder, new Thickness(2, 0, 0, 0));

        FocusPrimaryButton.Background = FocusButtonGradient(color, 0.26d);
        FocusPrimaryButton.BorderBrush = AlphaBrush(color, 0.42d);
        FocusPrimaryButton.BorderThickness = new Thickness(1);
        FocusPrimaryButton.Effect = FocusPrimaryShadow;
        FocusPrimaryButton.FontWeight = FontWeights.SemiBold;

        foreach (var button in new[] { FocusSecondaryButton, FocusTertiaryButton, FocusRepeatButton })
        {
            button.Background = FocusButtonGradient(color, 0.14d);
            button.BorderBrush = AlphaBrush(color, 0.24d);
            button.BorderThickness = new Thickness(1);
            button.Effect = FocusSecondaryShadow;
        }
    }

    /// <summary>
    /// Paints the inner glow: a warm orange rim that belongs to no other state on the card, so the
    /// alert is unmistakable without a colour the glass cannot carry. Rebuilt only on change.
    /// </summary>
    private void ApplyFocusAlertGlow(Color color)
    {
        if (_focusGlowColor == color) return;
        _focusGlowColor = color;

        // Brightest at the very edge and fading toward the middle: a rim of light, not a wash.
        var brush = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.5d, 0.5d),
            Center = new Point(0.5d, 0.5d),
            RadiusX = 0.78d,
            RadiusY = 0.78d
        };
        brush.GradientStops.Add(new GradientStop(WithAlpha(color, 0d), 0d));
        brush.GradientStops.Add(new GradientStop(WithAlpha(color, 0.12d), 0.6d));
        brush.GradientStops.Add(new GradientStop(WithAlpha(color, 0.5d), 1d));
        brush.Freeze();
        FocusAlertGlow.Background = brush;
        // A crisp rim beside the soft wash: the line is what reads from across the room.
        FocusAlertGlow.BorderBrush = AlphaBrush(color, 0.55d);
    }

    private static Brush FocusButtonGradient(Color color, double topAlpha)    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.5d, 0d),
            EndPoint = new Point(0.5d, 1d)
        };
        brush.GradientStops.Add(new GradientStop(WithAlpha(color, topAlpha), 0d));
        brush.GradientStops.Add(new GradientStop(WithAlpha(color, topAlpha * 0.35d), 0.55d));
        brush.GradientStops.Add(new GradientStop(WithAlpha(color, 0.02d), 1d));
        brush.Freeze();
        return brush;
    }

    private static Brush AlphaBrush(Color color, double alpha) => new SolidColorBrush(WithAlpha(color, alpha));

    private static Color WithAlpha(Color color, double alpha) =>
        Color.FromArgb((byte)Math.Round(Math.Clamp(alpha, 0d, 1d) * 255d), color.R, color.G, color.B);

    private void FocusMode_Click(object sender, RoutedEventArgs e)
    {
        if (_focus is not { } focus) return;
        AcknowledgeFocusAlert();
        // Any half-typed text belongs to the tab being left, so settle it first.
        EndTaskEdit(commit: true);
        EndLengthEdit(commit: false);
        focus.Mode = ReferenceEquals(sender, FocusPomodoroTab)
            ? FocusCardMode.Pomodoro
            : ReferenceEquals(sender, FocusReminderTab)
                ? FocusCardMode.Reminder
                : FocusCardMode.Countdown;
        CommitFocusChange();
    }

    private void FocusPrimary_Click(object sender, RoutedEventArgs e)
    {
        if (_focus is not { } focus) return;
        AcknowledgeFocusAlert();
        var now = DateTimeOffset.Now;
        switch (focus.Mode)
        {
            case FocusCardMode.Countdown:
                if (focus.CountdownRunning)
                {
                    FocusAssistantRules.PauseCountdown(focus, now);
                }
                else
                {
                    if (focus.CountdownRemainingSeconds <= 0)
                    {
                        focus.CountdownRemainingSeconds = Math.Max(1, focus.CountdownSeconds);
                    }
                    FocusAssistantRules.StartCountdown(focus, now);
                }
                break;
            case FocusCardMode.Pomodoro:
                if (focus.PhaseRunning)
                {
                    FocusAssistantRules.PausePhase(focus, now);
                }
                else
                {
                    FocusAssistantRules.StartPhase(focus, now);
                }
                break;
            default:
                if (FocusAssistantRules.ActiveReminder(focus) is { } current)
                {
                    // A paused loop is resumed by this click; a parked one is started; once it is
                    // actually running, the button is the check-in again.
                    if (current.Paused)
                    {
                        _reminderResumedAt = now;
                        FocusAssistantRules.ToggleReminder(focus, current, now, false);
                    }
                    else if (current.AwaitingStart && !FocusAssistantRules.IsReminderExhausted(current))
                    {
                        FocusAssistantRules.StartReminder(focus, current, now);
                    }
                    else
                    {
                        // 恢复 turns the same button into 打卡, so a held-down or double click would
                        // otherwise log a check-in the user never asked for.
                        if (now - _reminderResumedAt < TimeSpan.FromMilliseconds(450)) break;
                        FocusAssistantRules.CheckIn(focus, current, now);
                    }
                }
                break;
        }
        CommitFocusChange();
    }

    private DateTimeOffset _reminderResumedAt = DateTimeOffset.MinValue;

    private void FocusSecondary_Click(object sender, RoutedEventArgs e)
    {
        if (_focus is not { } focus) return;
        AcknowledgeFocusAlert();
        var now = DateTimeOffset.Now;
        switch (focus.Mode)
        {
            case FocusCardMode.Countdown:
                FocusAssistantRules.ResetCountdown(focus);
                break;
            case FocusCardMode.Pomodoro:
                FocusAssistantRules.ResetPhase(focus);
                break;
            default:
                if (FocusAssistantRules.ActiveReminder(focus) is { } current)
                {
                    var askToRestart = FocusAssistantRules.UndoCheckIn(focus, current, now);
                    if (askToRestart)
                    {
                        // Three undos in a row reads as "this reminder is wrong", not as one more
                        // correction, so the card offers to start it over instead of silently
                        // peeling another row off.
                        Activate();
                        var restart = FocusRestartPromptWindow.Ask(
                            this,
                            current.Name,
                            "从头开始提醒？",
                            $"「{current.Name}」已经连续撤销 {FocusAssistantRules.UndoStreakBeforeRestartPrompt} 次打卡，看起来这一轮不太对。",
                            "从头开始：清零今天的次数，从现在起重新计时",
                            "只撤销这次：打卡数减一，其他都不动",
                            "从头开始",
                            "只撤销这次");
                        if (restart)
                        {
                            FocusAssistantRules.RestartFromScratch(focus, current, now);
                        }
                        else
                        {
                            current.UndoStreak = 0;
                        }
                    }
                }
                break;
        }
        CommitFocusChange();
    }

    private void FocusTertiary_Click(object sender, RoutedEventArgs e)
    {
        if (_focus is not { } focus) return;
        AcknowledgeFocusAlert();
        var now = DateTimeOffset.Now;
        switch (focus.Mode)
        {
            case FocusCardMode.Countdown:
                // A plain countdown has no third action; the slot is hidden in UpdateFocusView.
                break;
            case FocusCardMode.Pomodoro:
                FocusAssistantRules.SkipPhase(focus);
                break;
            default:
                if (FocusAssistantRules.ActiveReminder(focus) is not { } current) break;
                // The button only ever pauses: 恢复 on the main button is the way back, so pressing
                // 暂停 again is a repeat that the card counts instead of a hidden toggle.
                var askToClose = FocusAssistantRules.ToggleReminder(focus, current, now, paused: true);
                if (askToClose)
                {
                    // Three presses in a row without resuming is read as "stop this reminder", so
                    // the card asks before parking it for the rest of the day.
                    Activate();
                    var close = FocusRestartPromptWindow.Ask(
                        this,
                        current.Name,
                        "关闭这次提醒？",
                        $"「{current.Name}」已经连续按了 {FocusAssistantRules.PauseStreakBeforeClosePrompt} 次暂停，要把它关掉吗？",
                        "关闭提醒：今天不再响，点「开始」才重新计时",
                        "不关闭：只是暂停，点「恢复」继续",
                        "关闭提醒",
                        "不关闭");
                    if (close)
                    {
                        FocusAssistantRules.CloseForToday(focus, current, now);
                    }
                    else
                    {
                        // Staying paused is the ordinary outcome; the press run starts over so the
                        // question does not come back on the very next click.
                        current.PauseStreak = 0;
                    }
                }
                break;
        }
        CommitFocusChange();
    }

    /// <summary>Flips between the repeating reminders; the card always shows one at a time.</summary>
    private void FocusReminderStep(int delta)
    {
        if (_focus is not { } focus || focus.Mode != FocusCardMode.Reminder) return;
        var count = focus.Reminders.Count;
        if (count <= 1) return;
        EndTaskEdit(commit: true);
        EndLengthEdit(commit: false);
        focus.ActiveReminderIndex = ((focus.ActiveReminderIndex + delta) % count + count) % count;
        CommitFocusChange();
    }

    private void FocusReminderPrev_Click(object sender, RoutedEventArgs e) => FocusReminderStep(-1);

    private void FocusReminderNext_Click(object sender, RoutedEventArgs e) => FocusReminderStep(1);

    // ---- 卡片上的就地编辑 ----
    private bool _focusEditingTask;
    private bool _focusEditingLength;

    // Set once the editor has actually held the keyboard, so a failed Focus() never counts as
    // "the user left the box" and closes it right away.
    private bool _focusTaskEditHadFocus;
    private bool _focusLengthEditHadFocus;

    /// <summary>Any click that lands outside the open editor means "done typing, save it".</summary>
    private void OnCardPointerDown(object sender, MouseButtonEventArgs e)
    {
        if (!_focusEditingTask && !_focusEditingLength) return;
        var source = e.OriginalSource as DependencyObject;
        if (_focusEditingTask && IsWithin(source, FocusTaskInlineEditor)) return;
        if (_focusEditingLength && IsWithin(source, FocusDialTimeEditor)) return;
        CommitFocusEditors();
    }

    private void OnCardDeactivated(object? sender, EventArgs e) => CommitFocusEditors();

    private void CommitFocusEditors()
    {
        EndTaskEdit(commit: true);
        EndLengthEdit(commit: true);
    }

    /// <summary>
    /// Safety net for clicks the window never sees (another app or the desktop took the focus
    /// away). Runs once a second with the card's clock.
    /// </summary>
    private void CommitFocusEditorsIfFocusLeft()
    {
        if (_focusEditingTask)
        {
            if (FocusTaskInlineEditor.IsKeyboardFocusWithin)
            {
                _focusTaskEditHadFocus = true;
            }
            else if (_focusTaskEditHadFocus)
            {
                EndTaskEdit(commit: true);
            }
        }
        if (_focusEditingLength)
        {
            if (FocusDialTimeEditor.IsKeyboardFocusWithin)
            {
                _focusLengthEditHadFocus = true;
            }
            else if (_focusLengthEditHadFocus)
            {
                EndLengthEdit(commit: true);
            }
        }
    }

    private static bool IsWithin(DependencyObject? node, DependencyObject container)
    {
        while (node is not null)
        {
            if (ReferenceEquals(node, container)) return true;
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    /// <summary>
    /// Clicking the text line turns it into a box: the countdown names this round, the pomodoro
    /// names the current focus task. Both are saved on blur or Enter.
    /// </summary>
    private void FocusPrimaryText_Click(object sender, RoutedEventArgs e)
    {
        if (_focus is not { } focus || focus.Mode == FocusCardMode.Reminder) return;
        BeginTaskEdit(focus);
        e.Handled = true;
    }

    private void BeginTaskEdit(FocusAssistantState focus)
    {
        _focusEditingTask = true;
        _focusTaskEditHadFocus = false;
        FocusTaskInlineEditor.Text = focus.Mode == FocusCardMode.Countdown
            ? focus.CountdownTaskName
            : focus.TaskName;
        FocusPrimaryText.Visibility = Visibility.Collapsed;
        FocusTaskInlineEditor.Visibility = Visibility.Visible;
        FocusTaskEditHint.Visibility = FocusTaskInlineEditor.Text.Length == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        FocusTaskInlineEditor.Focus();
        FocusTaskInlineEditor.SelectAll();
    }

    private void FocusTaskInlineEditor_TextChanged(object sender, TextChangedEventArgs e) =>
        FocusTaskEditHint.Visibility = FocusTaskInlineEditor.Text.Length == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void EndTaskEdit(bool commit)
    {
        if (!_focusEditingTask) return;
        _focusEditingTask = false;
        if (commit && _focus is { } focus)
        {
            var name = FocusTaskInlineEditor.Text.Trim();
            if (focus.Mode == FocusCardMode.Countdown)
            {
                focus.CountdownTaskName = name;
            }
            else
            {
                focus.TaskName = name;
            }
            _requestSave?.Invoke();
        }
        FocusTaskInlineEditor.Visibility = Visibility.Collapsed;
        FocusTaskEditHint.Visibility = Visibility.Collapsed;
        FocusPrimaryText.Visibility = Visibility.Visible;
        UpdateFocusView();
    }

    private void FocusTaskInlineEditor_LostFocus(object sender, RoutedEventArgs e) => EndTaskEdit(commit: true);

    private void FocusTaskInlineEditor_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            EndTaskEdit(commit: true);
            Keyboard.ClearFocus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            EndTaskEdit(commit: false);
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    /// <summary>Clicking the ring's time lets the countdown length be typed right there.</summary>
    private void FocusDialTime_Click(object sender, RoutedEventArgs e)
    {
        if (_focus is not { } focus || focus.Mode != FocusCardMode.Countdown) return;
        BeginLengthEdit(focus);
        e.Handled = true;
    }

    private void BeginLengthEdit(FocusAssistantState focus)
    {
        _focusEditingLength = true;
        _focusLengthEditHadFocus = false;
        FocusDialTimeEditor.Text = FormatLength(focus.CountdownSeconds);
        FocusDialTime.Visibility = Visibility.Collapsed;
        FocusDialTimeEditor.Visibility = Visibility.Visible;
        FocusDialTimeEditor.Focus();
        FocusDialTimeEditor.SelectAll();
    }

    private void EndLengthEdit(bool commit)
    {
        if (!_focusEditingLength) return;
        _focusEditingLength = false;
        if (commit && _focus is { } focus && TryParseLength(FocusDialTimeEditor.Text, out var seconds))
        {
            focus.CountdownSeconds = seconds;
            focus.CountdownRemainingSeconds = seconds;
            focus.CountdownRunning = false;
            focus.CountdownEndsAt = null;
            _requestSave?.Invoke();
        }
        FocusDialTimeEditor.Visibility = Visibility.Collapsed;
        FocusDialTime.Visibility = Visibility.Visible;
        UpdateFocusView();
    }

    private void FocusDialTimeEditor_LostFocus(object sender, RoutedEventArgs e) => EndLengthEdit(commit: true);

    private void FocusDialTimeEditor_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            EndLengthEdit(commit: true);
            Keyboard.ClearFocus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            EndLengthEdit(commit: false);
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    /// <summary>"25" means minutes, "1.5" also works, and "25:00" / "1:02:05" are accepted too.</summary>
    private static bool TryParseLength(string? text, out int seconds)
    {
        seconds = 0;
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return false;

        if (text.Contains(':'))
        {
            var parts = text.Split(':', StringSplitOptions.RemoveEmptyEntries);
            double total = 0;
            foreach (var part in parts)
            {
                if (!double.TryParse(part, out var value) || value < 0) return false;
                total = total * 60 + value;
            }
            seconds = (int)Math.Round(total);
        }
        else if (double.TryParse(text, out var minutes) && minutes > 0)
        {
            seconds = (int)Math.Round(minutes * 60);
        }
        else
        {
            return false;
        }

        seconds = Math.Clamp(seconds, 5, FocusAssistantRules.MaxCountdownSeconds);
        return true;
    }

    private static string FormatLength(int seconds) =>
        seconds % 60 == 0
            ? (seconds / 60).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : (seconds / 60d).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    private double _focusFontScale = 1d;


    /// <summary>Ring thickness for the current card size; the alert state thickens it further.</summary>
    private double _focusRingStroke = 5d;
    // Text currently shown inside the ring; the dial font is sized from its length.
    private string _dialText = string.Empty;

    /// <summary>Ring percentage the arc geometry was last built for (rounded to half a percent).</summary>
    private double _focusRingPercent = double.NaN;

    /// <summary>Whether the hint line was last painted in its "time is up" look.</summary>
    private bool? _focusHintAlerting;

    // Last box the layout was computed for, so the once-a-second refresh does not restyle the
    // card when nothing about its size has changed.
    private double _focusLayoutWidth;
    private double _focusLayoutHeight;
    private double _focusLayoutFontScale;

    /// <summary>Whether the fourth button was on the card when the layout was computed.</summary>
    private bool _focusLayoutRepeat;
    private bool _applyingFocusLayout;

    /// <summary>Narrow cards drop the extra statistics from the second line instead of ellipsising.</summary>
    private bool _focusCompact;

    /// <summary>Gap between the action buttons, refreshed by <see cref="ApplyFocusLayout"/>.</summary>
    private double _focusButtonGap = 8d;

    /// <summary>
    /// What the last button pass painted. The card re-renders once a second, and rebuilding a
    /// dozen frozen brushes plus four shadows every tick is pure garbage for no visual change.
    /// </summary>
    private (FocusCardMode Mode, Color Ink)? _focusLook;

    // Shared, frozen shadows: a DropShadowEffect cannot be mutated once frozen, and every button
    // wearing the same one avoids a new effect object (and its render target) per render pass.
    private static readonly System.Windows.Media.Effects.DropShadowEffect FocusPrimaryShadow =
        CreateFocusShadow(7d, 1.5d, 0.22d);
    private static readonly System.Windows.Media.Effects.DropShadowEffect FocusSecondaryShadow =
        CreateFocusShadow(5d, 1d, 0.14d);

    private static System.Windows.Media.Effects.DropShadowEffect CreateFocusShadow(
        double blur, double depth, double opacity)
    {
        var shadow = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = blur,
            ShadowDepth = depth,
            Direction = 270d,
            Opacity = opacity
        };
        shadow.Freeze();
        return shadow;
    }

    /// <summary>
    /// Places the action buttons for the current state: one row of four when "再来一次" is on the
    /// card, three columns when it is not, and a 2 x 2 block on a narrow card so a four-character
    /// label never has to be clipped.
    /// </summary>
    private void ApplyFocusButtonPlacement()
    {
        var gap = _focusButtonGap;
        var buttons = new[] { FocusPrimaryButton, FocusSecondaryButton, FocusTertiaryButton, FocusRepeatButton };
        for (var i = 0; i < buttons.Length; i++)
        {
            Grid.SetColumn(buttons[i], i);
            Grid.SetRow(buttons[i], 0);
            Grid.SetColumnSpan(buttons[i], 1);
            buttons[i].Margin = new Thickness(0);
        }

        if (FocusRepeatButton.Visibility != Visibility.Visible)
        {
            FocusButtonCol3.Width = new GridLength(0);
            FocusButtonRow1.Height = new GridLength(0);
            // A plain countdown has no third action at all, so its two buttons take the row.
            FocusButtonCol2.Width = FocusTertiaryButton.Visibility == Visibility.Visible
                ? new GridLength(1, GridUnitType.Star)
                : new GridLength(0);
            FocusSecondaryButton.Margin = new Thickness(gap, 0, 0, 0);
            FocusTertiaryButton.Margin = new Thickness(gap, 0, 0, 0);
            return;
        }

        FocusButtonCol2.Width = new GridLength(1, GridUnitType.Star);

        FocusButtonCol3.Width = new GridLength(1, GridUnitType.Star);
        if (_focusCompact)
        {
            // 2 x 2: every button takes half the width, so each pair spans two of the four columns.
            FocusButtonRow1.Height = GridLength.Auto;
            foreach (var button in buttons) Grid.SetColumnSpan(button, 2);
            Grid.SetColumn(FocusSecondaryButton, 2);
            Grid.SetColumn(FocusTertiaryButton, 0);
            Grid.SetRow(FocusTertiaryButton, 1);
            Grid.SetColumn(FocusRepeatButton, 2);
            Grid.SetRow(FocusRepeatButton, 1);
            FocusSecondaryButton.Margin = new Thickness(gap, 0, 0, 0);
            FocusTertiaryButton.Margin = new Thickness(0, gap, 0, 0);
            FocusRepeatButton.Margin = new Thickness(gap, gap, 0, 0);
            return;
        }

        FocusButtonRow1.Height = new GridLength(0);
        FocusSecondaryButton.Margin = new Thickness(gap, 0, 0, 0);
        FocusTertiaryButton.Margin = new Thickness(gap, 0, 0, 0);
        FocusRepeatButton.Margin = new Thickness(gap, 0, 0, 0);
    }

    /// <summary>
    /// Sizes every piece of the card from the card's own box. The numbers are the design at the
    /// default card size (roughly 304 x 178 of inner space) and the scale follows the box, so a
    /// card dragged larger grows its ring, its type and its buttons together instead of leaving a
    /// small block floating in empty space.
    /// </summary>
    private void ApplyFocusLayout()
    {
        if (_applyingFocusLayout) return;
        var card = FocusAssistantCard;
        var width = card.ActualWidth - card.Padding.Left - card.Padding.Right;
        var height = card.ActualHeight - card.Padding.Top - card.Padding.Bottom;
        if (width <= 1d || height <= 1d) return;

        var fontScale = Math.Clamp(_focusFontScale, 0.85d, 1.3d);
        var repeatShown = FocusRepeatButton.Visibility == Visibility.Visible;
        if (Math.Abs(width - _focusLayoutWidth) < 0.5d
            && Math.Abs(height - _focusLayoutHeight) < 0.5d
            && Math.Abs(fontScale - _focusLayoutFontScale) < 0.01d
            && repeatShown == _focusLayoutRepeat)
        {
            return;
        }

        _applyingFocusLayout = true;
        try
        {
            var scale = Math.Clamp(Math.Min(width / 304d, height / 178d), 0.78d, 2.3d) * fontScale;
            // Type gets its own, slightly larger curve than the ring: on the default card the
            // labels were reading smaller than the dial deserved.
            var typeScale = Math.Clamp(Math.Min(width / 294d, height / 172d), 0.84d, 2.4d) * fontScale;
            _focusCompact = width < 300d;

            var caption = Math.Clamp(13.5d * typeScale, 11.5d, 24d);
            var body = Math.Clamp(16.5d * typeScale, 13.5d, 30d);
            var subhead = Math.Clamp(18.5d * typeScale, 15d, 35d);
            // The three mode tabs and the card's headline sit a touch above the caption/body curve:
            // they are what the eye lands on first and were reading a size smaller than they look
            // in the rest of the app.
            var tabFont = Math.Clamp(caption * 1.08d, 12d, 26d);
            var headlineFont = Math.Clamp(body * 1.06d, 14d, 32d);
            var tabHeight = Math.Clamp(24d * typeScale, 20d, 38d);
            var buttonHeight = Math.Clamp(31d * typeScale, 26d, 50d);
            // Four labels in a row leave less room each: tighten the side padding and drop the
            // minimum width so "再来一次" sits inside its column instead of being clipped.
            var fourButtons = FocusRepeatButton.Visibility == Visibility.Visible && !_focusCompact;
            var buttonPadding = fourButtons
                ? Math.Clamp(5d * scale, 3d, 12d)
                : Math.Clamp(12d * scale, 6d, 26d);
            var buttonGap = Math.Clamp(8d * scale, 4d, 16d);

            FocusAssistantTitleText.FontSize = subhead;

            foreach (var tab in new[] { FocusCountdownTab, FocusPomodoroTab, FocusReminderTab })
            {
                tab.FontSize = tabFont;
                tab.Height = tabHeight;
                var side = Math.Clamp(6d * scale, 4d, 12d);
                tab.Padding = new Thickness(side, 0, side, 0);
            }

            foreach (var button in new[] { FocusPrimaryButton, FocusSecondaryButton, FocusTertiaryButton, FocusRepeatButton })
            {
                button.FontSize = caption;
                button.Height = buttonHeight;
                button.Padding = new Thickness(buttonPadding, 0, buttonPadding, 0);
                button.MinWidth = fourButtons ? 0d : Math.Clamp(58d * scale, 44d, 120d);
            }
            _focusButtonGap = buttonGap;

            FocusPrimaryText.FontSize = headlineFont;
            FocusTaskInlineEditor.FontSize = headlineFont;
            FocusTaskEditHint.FontSize = headlineFont;
            FocusSecondaryText.FontSize = caption;
            FocusHintText.FontSize = caption;
            FocusReminderPrev.FontSize = body;
            FocusReminderNext.FontSize = body;
            FocusReminderPrev.Height = tabHeight;
            FocusReminderNext.Height = tabHeight;
            FocusReminderIndexText.FontSize = caption;

            // The dial may take the slack of a taller card, but never the room the buttons need.
            var buttonRows = FocusRepeatButton.Visibility == Visibility.Visible && _focusCompact ? 2 : 1;
            var buttonBlock = buttonHeight * buttonRows + buttonGap * (buttonRows - 1);
            var ring = Math.Clamp(
                Math.Min(width * (_focusCompact ? 0.38d : 0.44d), height - tabHeight - buttonBlock - 18d * scale),
                48d,
                340d);
            _focusRingStroke = Math.Clamp(5d * scale, 4d, 10d);
            FocusDial.Width = ring;
            FocusDial.Height = ring;
            FocusDialTrack.Width = ring;
            FocusDialTrack.Height = ring;
            FocusDialTrack.StrokeThickness = _focusRingStroke;
            // A new radius or thickness makes the cached arc geometry wrong.
            _focusRingPercent = double.NaN;

            ApplyDialFont(ring);
            FocusDialTimeEditor.Width = Math.Max(60d, ring * 0.8d);

            _focusLayoutWidth = width;
            _focusLayoutHeight = height;
            _focusLayoutFontScale = fontScale;
            _focusLayoutRepeat = repeatShown;
        }
        finally
        {
            _applyingFocusLayout = false;
        }
    }

    /// <summary>Starts the card's clock as soon as it is on screen.</summary>
    private void StartFocusClock()
    {
        if (_focus is null) return;
        AdvanceFocusClocks(DateTimeOffset.Now);
        UpdateFocusView();
        _focusTimer.Start();
    }
}

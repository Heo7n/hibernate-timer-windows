using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace HibernateTimer
{
    internal sealed class MainWindow : Window
    {
        private readonly DispatcherTimer countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly DispatcherTimer toastTimer = new DispatcherTimer();
        private HibernateCapability availability;
        private DateTime availabilityCheckedAt = DateTime.MinValue;
        private DateTime? targetTime;
        private bool editingExisting;
        private bool suppressInputEvents;
        private bool editDirty;
        private bool isBusy;
        private bool stateLoaded;
        private bool isClosed;
        private bool deferredStateRefresh;
        private bool deferredForceAvailability;
        private int refreshGeneration;
        private PlanKind currentPlanKind = PlanKind.None;
        private bool currentAnyExecuting;
        private DateTime processingObservedAt = DateTime.MinValue;
        private DateTime lastStateReadStartedAt = DateTime.MinValue;
        private string mode = "Loading";
        private Window templateScope;
        private Task<bool> automaticRefreshTask;
        private Task<PlanState> schedulerStateReadTask;
        private Task<PlanState> abandonedStateReadTask;
        private Task pendingWriteTask;
        private readonly DispatcherTimer resumeRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };

        private TextBlock HeaderHint, UnavailableTitle, UnavailableBody, EditorTitle, EditorSubtitle, CurrentPlanText,
            ValidationText, PreviewText, ActiveStatus, CountdownText, CountdownUnitText, TargetTimeText,
            ActiveHelpText, ActiveAvailabilityText, HistoryStatus, HistoryTitle, HistoryBody, HistoryNote, ToastText;
        private FrameworkElement UnavailableView, EditorView, ActiveView, HistoryView, ConditionsExpander,
            ConditionsPanel, Toast, ActiveAvailabilityPanel;
        private Button EnableHibernateButton, RecheckButton, SaveButton, BackButton, ModifyButton,
            CancelPlanButton, ActiveEnableButton, ActiveRecheckButton, NewPlanButton, ClearRecordButton,
            ConditionsToggle;
        private RadioButton Preset30, Preset60, Preset120, Preset240;
        private TextBox AmountInput;
        private ComboBox UnitInput;
        private ColumnDefinition BackGap, BackColumn;
        private Border HistoryCard;
        private Ellipse ActiveDot;
        private RadioButton[] presetControls;

        public MainWindow()
        {
            using (Stream xaml = typeof(MainWindow).Assembly.GetManifestResourceStream("HibernateTimer.MainWindow.xaml"))
            {
                if (xaml == null) throw new InvalidOperationException("程序界面资源不完整。");
                templateScope = (Window)XamlReader.Load(xaml);
                Width = templateScope.Width;
                MinWidth = templateScope.MinWidth;
                MaxWidth = templateScope.MaxWidth;
                MinHeight = templateScope.MinHeight;
                MaxHeight = templateScope.MaxHeight;
                SizeToContent = templateScope.SizeToContent;
                ResizeMode = templateScope.ResizeMode;
                Background = templateScope.Background;
                FontFamily = templateScope.FontFamily;
                UseLayoutRounding = templateScope.UseLayoutRounding;
                SnapsToDevicePixels = templateScope.SnapsToDevicePixels;
                TextOptions.SetTextFormattingMode(this, TextOptions.GetTextFormattingMode(templateScope));
                Title = templateScope.Title;
                WindowStartupLocation = templateScope.WindowStartupLocation;
                Resources = templateScope.Resources;
                BindControls();
                object content = templateScope.Content;
                templateScope.Content = null;
                Content = content;
            }
            using (Stream icon = typeof(MainWindow).Assembly.GetManifestResourceStream("HibernateTimer.Icon"))
            {
                if (icon != null) Icon = BitmapFrame.Create(icon, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            }
            WireEvents();
        }

        private T W<T>(string name) where T : class
        {
            T value = templateScope.FindName(name) as T;
            if (value == null) throw new InvalidOperationException("界面控件缺失：" + name);
            return value;
        }

        private void BindControls()
        {
            HeaderHint = W<TextBlock>("HeaderHint"); UnavailableView = W<FrameworkElement>("UnavailableView");
            UnavailableTitle = W<TextBlock>("UnavailableTitle"); UnavailableBody = W<TextBlock>("UnavailableBody");
            EnableHibernateButton = W<Button>("EnableHibernateButton"); RecheckButton = W<Button>("RecheckButton");
            EditorView = W<FrameworkElement>("EditorView"); EditorTitle = W<TextBlock>("EditorTitle");
            EditorSubtitle = W<TextBlock>("EditorSubtitle"); CurrentPlanText = W<TextBlock>("CurrentPlanText");
            Preset30 = W<RadioButton>("Preset30"); Preset60 = W<RadioButton>("Preset60");
            Preset120 = W<RadioButton>("Preset120"); Preset240 = W<RadioButton>("Preset240");
            AmountInput = W<TextBox>("AmountInput"); UnitInput = W<ComboBox>("UnitInput");
            ValidationText = W<TextBlock>("ValidationText"); PreviewText = W<TextBlock>("PreviewText");
            SaveButton = W<Button>("SaveButton"); BackButton = W<Button>("BackButton");
            BackGap = W<ColumnDefinition>("BackGap"); BackColumn = W<ColumnDefinition>("BackColumn");
            ActiveView = W<FrameworkElement>("ActiveView"); ActiveStatus = W<TextBlock>("ActiveStatus");
            ActiveDot = W<Ellipse>("ActiveDot"); CountdownText = W<TextBlock>("CountdownText");
            CountdownUnitText = W<TextBlock>("CountdownUnitText"); TargetTimeText = W<TextBlock>("TargetTimeText");
            ActiveHelpText = W<TextBlock>("ActiveHelpText");
            ActiveAvailabilityPanel = W<FrameworkElement>("ActiveAvailabilityPanel");
            ActiveAvailabilityText = W<TextBlock>("ActiveAvailabilityText");
            ActiveEnableButton = W<Button>("ActiveEnableButton"); ActiveRecheckButton = W<Button>("ActiveRecheckButton");
            ModifyButton = W<Button>("ModifyButton"); CancelPlanButton = W<Button>("CancelPlanButton");
            HistoryView = W<FrameworkElement>("HistoryView"); HistoryCard = W<Border>("HistoryCard");
            HistoryStatus = W<TextBlock>("HistoryStatus"); HistoryTitle = W<TextBlock>("HistoryTitle");
            HistoryBody = W<TextBlock>("HistoryBody"); HistoryNote = W<TextBlock>("HistoryNote"); NewPlanButton = W<Button>("NewPlanButton");
            ClearRecordButton = W<Button>("ClearRecordButton"); Toast = W<FrameworkElement>("Toast");
            ToastText = W<TextBlock>("ToastText"); ConditionsExpander = W<FrameworkElement>("ConditionsExpander");
            ConditionsToggle = W<Button>("ConditionsToggle"); ConditionsPanel = W<FrameworkElement>("ConditionsPanel");
            presetControls = new[] { Preset30, Preset60, Preset120, Preset240 };
        }

        private void WireEvents()
        {
            Preset30.Checked += delegate { SetPreset(30, Preset30); };
            Preset60.Checked += delegate { SetPreset(60, Preset60); };
            Preset120.Checked += delegate { SetPreset(120, Preset120); };
            Preset240.Checked += delegate { SetPreset(240, Preset240); };
            AmountInput.TextChanged += delegate { if (!suppressInputEvents) { editDirty = true; ClearPresets(); UpdatePreview(false); } };
            UnitInput.SelectionChanged += delegate { if (!suppressInputEvents) { editDirty = true; ClearPresets(); UpdatePreview(false); } };
            AmountInput.PreviewTextInput += delegate(object sender, TextCompositionEventArgs e) { e.Handled = !System.Text.RegularExpressions.Regex.IsMatch(e.Text, "^[0-9.,]+$"); };
            DataObject.AddPastingHandler(AmountInput, delegate(object sender, DataObjectPastingEventArgs e)
            {
                string text = e.DataObject.GetDataPresent(DataFormats.Text) ? Convert.ToString(e.DataObject.GetData(DataFormats.Text)) : null;
                if (text == null || !System.Text.RegularExpressions.Regex.IsMatch(text, "^[0-9.,]+$")) e.CancelCommand();
            });
            SaveButton.Click += async delegate { await SavePlanAsync(); };
            ModifyButton.Click += async delegate
            {
                if (isBusy) return;
                if (currentPlanKind == PlanKind.Awaiting || currentPlanKind == PlanKind.AwaitingResult || currentPlanKind == PlanKind.Executing ||
                    (currentPlanKind == PlanKind.DuplicateRisk && currentAnyExecuting))
                    await RefreshStateAsync(false);
                else ShowEditor(true);
            };
            BackButton.Click += async delegate { if (!isBusy) await RefreshStateAsync(false); };
            NewPlanButton.Click += async delegate
            {
                if (isBusy) return;
                if (availability != null && !availability.Available)
                {
                    if (availability.CanEnable) await EnableHibernateAsync(); else await RefreshStateAsync(true);
                }
                else ShowEditor(false);
            };
            CancelPlanButton.Click += async delegate { await CancelPlanAsync(); };
            ClearRecordButton.Click += async delegate { await ClearRecordAsync(); };
            RecheckButton.Click += async delegate { if (!isBusy) await RefreshStateAsync(true); };
            ActiveRecheckButton.Click += async delegate { if (!isBusy) await RefreshStateAsync(true); };
            EnableHibernateButton.Click += async delegate { await EnableHibernateAsync(); };
            ActiveEnableButton.Click += async delegate { await EnableHibernateAsync(); };
            ConditionsToggle.Click += delegate
            {
                bool show = ConditionsPanel.Visibility != Visibility.Visible;
                SetVisible(ConditionsPanel, show);
                ConditionsToggle.Content = show ? "ⓘ  收起使用限制" : "ⓘ  使用限制";
                AutomationProperties.SetName(ConditionsToggle, show ? "使用限制，已展开" : "使用限制，已折叠");
            };
            PreviewKeyDown += OnPreviewKeyDown;
            countdownTimer.Tick += delegate { if (mode == "Active") UpdateActiveCountdown(); };
            toastTimer.Tick += delegate { toastTimer.Stop(); SetVisible(Toast, false); };
            resumeRefreshTimer.Tick += delegate
            {
                resumeRefreshTimer.Stop();
                if (stateLoaded && mode == "Active") RequestStateRefresh(true, false);
            };
            Activated += delegate { if (stateLoaded && mode == "Active") RequestStateRefresh(true, false); };
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            ContentRendered += async delegate
            {
                MaxHeight = Math.Max(360, Math.Min(760, SystemParameters.WorkArea.Height - 24));
                await RefreshStateAsync(false);
                stateLoaded = true;
                countdownTimer.Start();
                Activate();
            };
            Closing += delegate(object sender, CancelEventArgs e)
            {
                if (!isBusy) return;
                e.Cancel = true;
                ShowToast("Windows 正在完成当前操作，请稍候再关闭程序。", true);
            };
            Closed += delegate
            {
                isClosed = true;
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                countdownTimer.Stop(); toastTimer.Stop(); resumeRefreshTimer.Stop();
            };
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.Resume || isClosed) return;
            try
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (isClosed) return;
                    processingObservedAt = DateTime.Now;
                    resumeRefreshTimer.Stop();
                    resumeRefreshTimer.Start();
                }), DispatcherPriority.Background);
            }
            catch (InvalidOperationException) { }
        }

        private static Task<T> RunScheduler<T>(Func<SchedulerManager, T> operation)
        {
            return Task.Run(delegate
            {
                using (var identity = WindowsIdentity.GetCurrent())
                using (var manager = new SchedulerManager(identity))
                    return operation(manager);
            });
        }

        private static void SetVisible(FrameworkElement control, bool show) { control.Visibility = show ? Visibility.Visible : Visibility.Collapsed; }
        private static Brush BrushFrom(string color) { return (Brush)new BrushConverter().ConvertFromString(color); }

        private string FormatTarget(DateTime time)
        {
            if (time.Date == DateTime.Today) return "今天 " + time.ToString("HH:mm");
            if (time.Date == DateTime.Today.AddDays(1)) return "明天 " + time.ToString("HH:mm");
            return time.ToString("MM月dd日 HH:mm");
        }

        private static string FormatCountdown(TimeSpan left)
        {
            int seconds = Math.Max(0, (int)Math.Ceiling(left.TotalSeconds));
            int days = seconds / 86400, hours = seconds % 86400 / 3600, minutes = seconds % 3600 / 60, secs = seconds % 60;
            if (days > 0) return String.Format("{0} 天 {1:00}:{2:00}:{3:00}", days, hours, minutes, secs);
            if (seconds >= 3600) return String.Format("{0:00}:{1:00}:{2:00}", seconds / 3600, minutes, secs);
            return String.Format("{0:00}:{1:00}", seconds / 60, secs);
        }

        private HibernateCapability GetAvailability(bool force)
        {
            if (!force && availability != null && (DateTime.Now - availabilityCheckedAt).TotalMinutes < 5) return availability;
            try { availability = PowerCapabilities.Read(); }
            catch { availability = new HibernateCapability { Kind = CapabilityKind.Unknown, Message = "暂时无法检查 Windows 的休眠功能，请稍后重试。" }; }
            availabilityCheckedAt = DateTime.Now;
            return availability;
        }

        private void ShowToast(string text, bool error)
        {
            toastTimer.Stop(); ToastText.Text = text;
            Toast.SetValue(Border.BackgroundProperty, BrushFrom(error ? "#FEF3F2" : "#F0FDF4"));
            Toast.SetValue(Border.BorderBrushProperty, BrushFrom(error ? "#FECDCA" : "#BBF7D0"));
            ToastText.Foreground = BrushFrom(error ? "#B42318" : "#166534");
            SetVisible(Toast, true); Toast.Opacity = 1;
            toastTimer.Interval = TimeSpan.FromSeconds(error ? 4 : 2.2); toastTimer.Start();
        }

        private void ShowFriendlyError(string operation, Exception exception)
        {
            string text = exception.Message ?? "未知错误";
            if (text.IndexOf("Legacy task ownership conflict", StringComparison.OrdinalIgnoreCase) >= 0)
                ShowToast(operation + "未继续：旧任务名称已被其他程序使用，为避免误删，未更改任何计划。", true);
            else if (text.IndexOf("Task ownership conflict", StringComparison.OrdinalIgnoreCase) >= 0)
                ShowToast(operation + "失败：发现同名的其他任务，为避免误删或覆盖，程序没有继续。", true);
            else if (text.IndexOf("denied", StringComparison.OrdinalIgnoreCase) >= 0 || text.Contains("拒绝访问") || text.Contains("0x80070005"))
                ShowToast(operation + "失败：Windows 没有授予所需权限。", true);
            else if (text.IndexOf("service", StringComparison.OrdinalIgnoreCase) >= 0 || text.Contains("服务") || text.Contains("0x80041315"))
                ShowToast(operation + "失败：Windows 任务计划服务当前不可用。", true);
            else if (text.IndexOf("too close to execution", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("can no longer be changed safely", StringComparison.OrdinalIgnoreCase) >= 0)
                ShowToast("原计划已接近或到达执行时间，不能再安全修改。状态已重新核对。", true);
            else if (text.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0)
                ShowToast(operation + "暂未完成：Windows 响应较慢，请稍后重试。", true);
            else if (text.IndexOf("Task state unavailable", StringComparison.OrdinalIgnoreCase) >= 0)
                ShowToast(operation + "暂未完成：Windows 计划状态暂时无法读取。", true);
            else
            {
                text = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (text.Length > 90) text = text.Substring(0, 90) + "…";
                ShowToast(operation + "失败：" + text, true);
            }
        }

        private void ClearPresets()
        {
            suppressInputEvents = true;
            foreach (RadioButton control in presetControls) control.IsChecked = false;
            suppressInputEvents = false;
        }

        private double? GetMinutes(bool showError)
        {
            ValidationText.Text = ""; SetVisible(ValidationText, false);
            double value;
            string normalized = (AmountInput.Text ?? "").Trim().Replace(',', '.');
            if (!Double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || value <= 0)
            {
                if (showError) { ValidationText.Text = "请输入有效时长。"; SetVisible(ValidationText, true); }
                return null;
            }
            double minutes = UnitInput.SelectedIndex == 0 ? value : value * 60;
            if (minutes < 1 || minutes > 43200)
            {
                if (showError) { ValidationText.Text = "可设置 1 分钟到 720 小时。"; SetVisible(ValidationText, true); }
                return null;
            }
            return minutes;
        }

        private void UpdatePreview(bool showError)
        {
            if (suppressInputEvents) return;
            double? minutes = GetMinutes(showError);
            SaveButton.IsEnabled = minutes.HasValue && (!editingExisting || editDirty);
            if (!minutes.HasValue) { PreviewText.Text = ""; return; }
            PreviewText.Text = (editingExisting ? "更新后：" : "预计") + FormatTarget(DateTime.Now.AddMinutes(minutes.Value)) + " 进入休眠";
        }

        private void SetPreset(int minutes, RadioButton selected)
        {
            if (suppressInputEvents) return;
            suppressInputEvents = true;
            UnitInput.SelectedIndex = minutes < 60 ? 0 : 1;
            AmountInput.Text = minutes < 60 ? minutes.ToString() : (minutes / 60).ToString();
            foreach (RadioButton control in presetControls) control.IsChecked = control == selected;
            suppressInputEvents = false; editDirty = true; UpdatePreview(false);
        }

        private void ShowUnavailable()
        {
            mode = "Unavailable"; currentPlanKind = PlanKind.None; currentAnyExecuting = false;
            SetVisible(UnavailableView, true); SetVisible(EditorView, false); SetVisible(ActiveView, false);
            SetVisible(HistoryView, false); SetVisible(ConditionsExpander, false); HeaderHint.Text = "Windows 休眠功能需要先准备好";
            if (availability.Kind == CapabilityKind.PlanError)
            { HeaderHint.Text = "Windows 计划状态暂时无法读取"; UnavailableTitle.Text = "暂时无法读取休眠计划"; UnavailableBody.Text = availability.Message; SetVisible(EnableHibernateButton, false); }
            else if (availability.Kind == CapabilityKind.Disabled)
            { UnavailableTitle.Text = "尚未启用休眠"; UnavailableBody.Text = availability.Message; SetVisible(EnableHibernateButton, true); }
            else if (availability.Kind == CapabilityKind.Unsupported)
            { UnavailableTitle.Text = "此电脑暂时无法休眠"; UnavailableBody.Text = availability.Message; SetVisible(EnableHibernateButton, false); }
            else
            { UnavailableTitle.Text = "暂时无法检查休眠功能"; UnavailableBody.Text = availability.Message; SetVisible(EnableHibernateButton, false); }
            Dispatcher.BeginInvoke(new Action(delegate { UnavailableTitle.Focus(); }), DispatcherPriority.Background);
        }

        private void ShowEditor(bool editing)
        {
            mode = editing ? "Edit" : "New"; currentPlanKind = PlanKind.None; currentAnyExecuting = false; editingExisting = editing;
            SetVisible(UnavailableView, false); SetVisible(EditorView, true); SetVisible(ActiveView, false); SetVisible(HistoryView, false); SetVisible(ConditionsExpander, true);
            HeaderHint.Text = editing ? "修改后会从现在重新计时" : "设置成功后可关闭程序，计划仍会执行";
            EditorTitle.Text = editing ? "修改休眠时间" : "多久后休眠？";
            EditorSubtitle.Text = editing ? "选择新的等待时长" : "选择常用时长，或在下方自定义";
            SaveButton.Content = editing ? "保存修改" : "开始计划"; SetVisible(BackButton, editing);
            if (editing)
            {
                BackGap.Width = new GridLength(10); BackColumn.Width = new GridLength(128);
                CurrentPlanText.Text = "当前：" + FormatTarget(targetTime.Value); SetVisible(CurrentPlanText, true); ClearPresets();
                double remaining = Math.Max(1, Math.Round((targetTime.Value - DateTime.Now).TotalMinutes, 2));
                suppressInputEvents = true; UnitInput.SelectedIndex = 0; AmountInput.Text = remaining.ToString(CultureInfo.InvariantCulture); suppressInputEvents = false;
            }
            else
            {
                BackGap.Width = new GridLength(0); BackColumn.Width = new GridLength(0); SetVisible(CurrentPlanText, false); SetPreset(120, Preset120);
            }
            editDirty = false; UpdatePreview(false); (editing ? (Control)BackButton : Preset120).Focus();
        }

        private void UpdateActiveCountdown()
        {
            if (currentPlanKind == PlanKind.Awaiting || currentPlanKind == PlanKind.AwaitingResult || currentPlanKind == PlanKind.Executing)
            {
                double observedSeconds = (DateTime.Now - processingObservedAt).TotalSeconds;
                if (observedSeconds >= 30)
                {
                    ActiveStatus.Text = "等待状态更新";
                    CountdownText.Text = "仍在等待 Windows 更新结果";
                    TargetTimeText.Text = "程序会继续自动检查，不会据此判断成功或失败";
                }
                double interval = observedSeconds < 30 ? 2 : observedSeconds < 300 ? 10 : 30;
                if ((DateTime.Now - lastStateReadStartedAt).TotalSeconds >= interval) RefreshAfterCountdown(false);
                return;
            }
            if (currentPlanKind == PlanKind.DuplicateRisk)
            {
                if (currentAnyExecuting && (DateTime.Now - lastStateReadStartedAt).TotalSeconds >= 10) RefreshAfterCountdown(false);
                return;
            }
            if (currentPlanKind != PlanKind.Active || !targetTime.HasValue) return;
            if (targetTime.Value <= DateTime.Now)
            {
                currentPlanKind = PlanKind.Awaiting;
                processingObservedAt = DateTime.Now;
                ShowProcessing(false);
                RefreshAfterCountdown(true);
                return;
            }
            TimeSpan left = targetTime.Value - DateTime.Now;
            CountdownText.FontFamily = new FontFamily("Consolas"); CountdownText.FontSize = 34; CountdownText.Text = FormatCountdown(left);
            CountdownUnitText.Text = left.TotalSeconds >= 86400 ? "天 · 时 : 分 : 秒" : left.TotalSeconds >= 3600 ? "时 : 分 : 秒" : "分 : 秒";
            SetVisible(CountdownUnitText, true); TargetTimeText.Text = FormatTarget(targetTime.Value) + " 进入休眠";
            bool canModifySafely = left.TotalSeconds > 60;
            ModifyButton.IsEnabled = canModifySafely;
            ActiveHelpText.Text = canModifySafely ? "重新打开仍可查看、修改或取消计划" : "计划即将执行；为避免与 Windows 同时操作，已停止修改";
        }

        private void RequestStateRefresh(bool immediate, bool forceAvailability)
        {
            if (isBusy)
            {
                deferredStateRefresh = true;
                deferredForceAvailability |= forceAvailability;
                return;
            }
            RefreshAfterCountdown(immediate, forceAvailability);
        }

        private void RunDeferredRefreshIfNeeded()
        {
            if (!deferredStateRefresh || isBusy || isClosed) return;
            bool force = deferredForceAvailability;
            deferredStateRefresh = deferredForceAvailability = false;
            RefreshAfterCountdown(true, force);
        }

        private async void RefreshAfterCountdown(bool immediate, bool forceAvailability = false)
        {
            if (isBusy) { deferredStateRefresh = true; deferredForceAvailability |= forceAvailability; return; }
            if (automaticRefreshTask != null && !automaticRefreshTask.IsCompleted &&
                (!immediate || (DateTime.Now - lastStateReadStartedAt).TotalSeconds < 8)) return;
            if (!immediate && (DateTime.Now - lastStateReadStartedAt).TotalSeconds < 1) return;
            automaticRefreshTask = RefreshStateAsync(forceAvailability);
            await automaticRefreshTask;
        }

        private void ShowProcessing(bool commandStarted)
        {
            ActiveDot.Fill = BrushFrom("#2563EB");
            ActiveStatus.Text = "正在确认结果";
            ActiveStatus.Foreground = BrushFrom("#1D4ED8");
            CountdownText.FontFamily = new FontFamily("Microsoft YaHei UI"); CountdownText.FontSize = 22;
            bool longWait = commandStarted && (DateTime.Now - processingObservedAt).TotalSeconds >= 30;
            CountdownText.Text = longWait ? "仍在等待 Windows 更新结果" : commandStarted ? "Windows 正在处理休眠请求…" : "等待 Windows 更新状态…";
            SetVisible(CountdownUnitText, false);
            TargetTimeText.Text = longWait
                ? "程序会继续自动检查，不会据此判断成功或失败"
                : commandStarted
                ? "计划已启动；恢复后会自动更新结果"
                : "计划已到时间，正在确认是否已启动";
            ActiveHelpText.Text = "状态会自动更新，也可关闭程序稍后查看";
            ModifyButton.Content = "刷新状态"; ModifyButton.IsEnabled = true;
            CancelPlanButton.Content = "取消计划"; CancelPlanButton.IsEnabled = !commandStarted;
        }

        private bool CanModifyCurrentPlan()
        {
            if (mode != "Active" || currentPlanKind == PlanKind.Awaiting || currentPlanKind == PlanKind.AwaitingResult ||
                currentPlanKind == PlanKind.Executing || currentPlanKind == PlanKind.DuplicateRisk) return false;
            return !targetTime.HasValue || (targetTime.Value - DateTime.Now).TotalSeconds > 60;
        }

        private void ShowActive(PlanState state)
        {
            bool focusStatus = mode != "Active" || currentPlanKind != state.Kind;
            PlanKind previousKind = currentPlanKind;
            mode = "Active"; currentPlanKind = state.Kind; currentAnyExecuting = state.AnyExecuting;
            editingExisting = false; targetTime = state.Target;
            if ((state.Kind == PlanKind.Awaiting || state.Kind == PlanKind.AwaitingResult || state.Kind == PlanKind.Executing) && previousKind != state.Kind)
                processingObservedAt = DateTime.Now;
            SetVisible(UnavailableView, false); SetVisible(EditorView, false); SetVisible(ActiveView, true); SetVisible(HistoryView, false);
            SetVisible(ConditionsExpander, true); SetVisible(ActiveAvailabilityPanel, false);
            HeaderHint.Text = "计划已保存到 Windows；关闭程序后仍会执行";
            if (state.Kind == PlanKind.DuplicateRisk)
            {
                ActiveDot.Fill = BrushFrom("#DC2626"); ActiveStatus.Text = "发现两个休眠计划"; ActiveStatus.Foreground = BrushFrom("#B42318");
                CountdownText.FontFamily = new FontFamily("Microsoft YaHei UI"); CountdownText.FontSize = 22;
                CountdownText.Text = state.AnyExecuting ? "等待 Windows 更新状态…" : "请取消后重新设置";
                SetVisible(CountdownUnitText, false); TargetTimeText.Text = state.AnyExecuting
                    ? "Windows 已开始处理其中一个计划，正在等待状态更新"
                    : "Windows 中同时存在新旧计划，可能导致两次休眠";
                HeaderHint.Text = state.AnyExecuting ? "检测到重复计划；当前正在等待 Windows 更新" : "检测到重复计划，请取消后重新设置";
                ActiveHelpText.Text = state.AnyExecuting ? "状态会自动更新，也可关闭程序稍后查看" : "取消全部计划后，再设置一个新的休眠时间";
                ModifyButton.Content = state.AnyExecuting ? "刷新状态" : "修改时间"; ModifyButton.IsEnabled = state.AnyExecuting;
                CancelPlanButton.Content = "取消全部计划"; CancelPlanButton.IsEnabled = !state.AnyExecuting;
            }
            else if (state.Kind == PlanKind.Awaiting)
            {
                HeaderHint.Text = "计划已到时间，正在从 Windows 获取结果";
                ShowProcessing(false);
            }
            else if (state.Kind == PlanKind.AwaitingResult)
            {
                HeaderHint.Text = "计划已启动，正在等待 Windows 更新结果";
                ShowProcessing(true);
            }
            else if (state.Kind == PlanKind.Executing)
            {
                HeaderHint.Text = "计划已启动，正在等待 Windows 更新结果";
                ShowProcessing(true);
            }
            else if (state.Kind == PlanKind.Disabled)
            {
                ActiveDot.Fill = BrushFrom("#D97706"); ActiveStatus.Text = "计划已停用"; ActiveStatus.Foreground = BrushFrom("#B45309");
                CountdownText.FontFamily = new FontFamily("Microsoft YaHei UI"); CountdownText.FontSize = 22; CountdownText.Text = "Windows 已停用计划";
                SetVisible(CountdownUnitText, false); TargetTimeText.Text = targetTime.HasValue ? "原定：" + FormatTarget(targetTime.Value) : "原定时间无法读取";
                ActiveHelpText.Text = "可修改时间，或取消这项已停用的计划";
                ModifyButton.Content = "修改时间"; ModifyButton.IsEnabled = true; CancelPlanButton.Content = "取消计划"; CancelPlanButton.IsEnabled = true;
            }
            else
            {
                ActiveDot.Fill = BrushFrom("#16A34A"); ActiveStatus.Text = "计划已生效"; ActiveStatus.Foreground = BrushFrom("#15803D");
                ActiveHelpText.Text = "重新打开仍可查看、修改或取消计划";
                ModifyButton.Content = "修改时间"; ModifyButton.IsEnabled = true; CancelPlanButton.Content = "取消计划"; CancelPlanButton.IsEnabled = true; UpdateActiveCountdown();
            }
            if (focusStatus) Dispatcher.BeginInvoke(new Action(delegate { ActiveStatus.Focus(); }), DispatcherPriority.Background);
        }

        private void ShowHistory(PlanState state)
        {
            mode = "History"; currentPlanKind = PlanKind.None; currentAnyExecuting = false;
            SetVisible(UnavailableView, false); SetVisible(EditorView, false); SetVisible(ActiveView, false); SetVisible(HistoryView, true); SetVisible(ConditionsExpander, true);
            HeaderHint.Text = "再次打开仍可查看；可以清除记录或设置新计划";
            SetVisible(HistoryNote, false);
            if (state.Kind == PlanKind.Completed)
            { HistoryStatus.Text = "命令已正常结束"; HistoryStatus.Foreground = BrushFrom("#15803D"); HistoryCard.Background = BrushFrom("#F0FDF4"); HistoryCard.BorderBrush = BrushFrom("#BBF7D0"); HistoryTitle.Text = "Windows 记录显示休眠命令已正常结束"; HistoryBody.Text = "执行时间：" + state.LastRun.Value.ToString("MM月dd日 HH:mm"); HistoryNote.Text = "这表示命令正常结束；是否实际进入休眠，仍取决于电脑和系统设置。"; SetVisible(HistoryNote, true); }
            else if (state.Kind == PlanKind.Failed)
            { HistoryStatus.Text = "执行未成功"; HistoryStatus.Foreground = BrushFrom("#B42318"); HistoryCard.Background = BrushFrom("#FEF3F2"); HistoryCard.BorderBrush = BrushFrom("#FECDCA"); HistoryTitle.Text = "休眠命令未正常结束"; HistoryBody.Text = "请确认休眠功能可用后重新设置。"; HistoryNote.Text = "Windows 返回代码：0x" + state.Result.ToString("X8"); SetVisible(HistoryNote, true); }
            else if (state.Kind == PlanKind.Missed)
            { HistoryStatus.Text = "计划已错过"; HistoryStatus.Foreground = BrushFrom("#B45309"); HistoryCard.Background = BrushFrom("#FFFBEB"); HistoryCard.BorderBrush = BrushFrom("#FDE68A"); HistoryTitle.Text = "上次计划没有按时执行"; HistoryBody.Text = "关机、注销或未能从睡眠唤醒都可能导致错过。"; }
            else
            { HistoryStatus.Text = "计划已结束"; HistoryStatus.Foreground = BrushFrom("#667085"); HistoryCard.Background = Brushes.White; HistoryCard.BorderBrush = BrushFrom("#E4E7EC"); HistoryTitle.Text = "上次计划已结束"; HistoryBody.Text = "可以设置新的休眠时间。"; }
            Dispatcher.BeginInvoke(new Action(delegate { HistoryStatus.Focus(); }), DispatcherPriority.Background);
        }

        private static async Task<PlanState> WaitForStateRead(Task<PlanState> readTask)
        {
            Task completed = await Task.WhenAny(readTask, Task.Delay(TimeSpan.FromSeconds(8)));
            if (completed != readTask)
                throw new TimeoutException("Windows task state query timed out");
            return await readTask;
        }

        private void MarkStateReadTimedOut(Task<PlanState> readTask)
        {
            if (schedulerStateReadTask != readTask) return;
            if (abandonedStateReadTask != null && !abandonedStateReadTask.IsCompleted)
                throw new InvalidOperationException("Windows task state query is still unavailable");
            abandonedStateReadTask = readTask;
            schedulerStateReadTask = null;
            var ignoredContinuation = readTask.ContinueWith(
                delegate(Task<PlanState> task) { var ignored = task.Exception; },
                TaskContinuationOptions.OnlyOnFaulted);
        }

        private async Task<PlanState> ReadPlanStateAsync(bool requireFresh)
        {
            Task<PlanState> readTask = schedulerStateReadTask;
            try
            {
                if (requireFresh && readTask != null && !readTask.IsCompleted)
                {
                    await WaitForStateRead(readTask);
                    readTask = null;
                }
                if (requireFresh || readTask == null || readTask.IsCompleted)
                {
                    readTask = RunScheduler(delegate(SchedulerManager manager) { return manager.GetPlanState(); });
                    schedulerStateReadTask = readTask;
                }
                return await WaitForStateRead(readTask);
            }
            catch (TimeoutException)
            {
                MarkStateReadTimedOut(readTask);
                throw;
            }
        }

        private bool HasPendingWrite()
        {
            return pendingWriteTask != null && !pendingWriteTask.IsCompleted;
        }

        private async Task<bool> WaitForWriteAsync(Task writeTask, bool forceAvailabilityAfterCompletion = false)
        {
            pendingWriteTask = writeTask;
            Task completed = await Task.WhenAny(writeTask, Task.Delay(TimeSpan.FromSeconds(8)));
            if (completed == writeTask)
            {
                try { await writeTask; }
                finally { if (pendingWriteTask == writeTask) pendingWriteTask = null; }
                return true;
            }
            ObserveTimedOutWrite(writeTask, forceAvailabilityAfterCompletion);
            return false;
        }

        private async void ObserveTimedOutWrite(Task writeTask, bool forceAvailabilityAfterCompletion)
        {
            try { await writeTask; }
            catch { }
            if (pendingWriteTask == writeTask) pendingWriteTask = null;
            if (isClosed) return;
            deferredStateRefresh = true;
            deferredForceAvailability |= forceAvailabilityAfterCompletion;
            RunDeferredRefreshIfNeeded();
        }

        private async Task<bool> RefreshStateAsync(bool forceAvailability, bool requireFresh = false)
        {
            if (isClosed) return false;
            lastStateReadStartedAt = DateTime.Now;
            int generation = ++refreshGeneration;
            GetAvailability(forceAvailability);
            PlanState state;
            try
            {
                state = await ReadPlanStateAsync(requireFresh);
            }
            catch
            {
                if (generation != refreshGeneration || isClosed) return false;
                if (mode == "Active")
                {
                    bool willRetry = currentPlanKind == PlanKind.Awaiting || currentPlanKind == PlanKind.AwaitingResult || currentPlanKind == PlanKind.Executing ||
                        (currentPlanKind == PlanKind.DuplicateRisk && currentAnyExecuting);
                    HeaderHint.Text = willRetry ? "状态暂时无法更新，将自动重试" : "本次状态未更新；计划仍由 Windows 保存";
                    if (currentPlanKind == PlanKind.Awaiting || currentPlanKind == PlanKind.AwaitingResult || currentPlanKind == PlanKind.Executing)
                        TargetTimeText.Text = "Windows 状态暂时无法读取，稍后会自动重试";
                    return false;
                }
                availability = new HibernateCapability { Kind = CapabilityKind.PlanError, Message = "暂时无法读取休眠计划，请稍后重试。" };
                ShowUnavailable(); return false;
            }
            if (isClosed || generation != refreshGeneration) return false;
            if (state.Kind == PlanKind.Active || state.Kind == PlanKind.Awaiting || state.Kind == PlanKind.AwaitingResult || state.Kind == PlanKind.Executing || state.Kind == PlanKind.Disabled || state.Kind == PlanKind.DuplicateRisk)
            {
                ShowActive(state);
                if (!availability.Available)
                {
                    SetVisible(ActiveAvailabilityPanel, true);
                    ActiveAvailabilityText.Text = "这个计划仍然存在，但休眠功能当前不可用。" + availability.Message + " 取消计划仍需使用下方“取消计划”。";
                    SetVisible(ActiveEnableButton, availability.CanEnable);
                }
                return true;
            }
            if (!availability.Available && state.Kind == PlanKind.None) { ShowUnavailable(); return true; }
            if (!availability.Available)
            {
                ShowHistory(state); NewPlanButton.Content = availability.CanEnable ? "启用休眠" : "重新检测";
                HistoryBody.Text += " 当前无法设置新计划：" + availability.Message; return true;
            }
            NewPlanButton.Content = "设置新计划";
            if (state.Kind == PlanKind.None) ShowEditor(false); else ShowHistory(state);
            return true;
        }

        private async Task SavePlanAsync()
        {
            if (isBusy) return;
            if (HasPendingWrite()) { ShowToast("Windows 仍在确认上一次操作，请勿重复提交；完成后会自动刷新。", true); return; }
            double? minutes = GetMinutes(true); if (!minutes.HasValue) return;
            GetAvailability(true); if (!availability.Available) { ShowToast("Windows 休眠当前不可用，请先重新检测或启用休眠。", true); await RefreshStateAsync(false); return; }
            string original = Convert.ToString(SaveButton.Content); bool wasEdit = editingExisting;
            bool refreshAfterFailure = false;
            try
            {
                isBusy = true; ++refreshGeneration; SaveButton.Content = "正在保存…"; SaveButton.IsEnabled = false;
                Task<RegistrationResult> writeTask = RunScheduler(delegate(SchedulerManager manager) { return manager.RegisterPlan(minutes.Value); });
                if (!await WaitForWriteAsync(writeTask))
                { ShowToast("Windows 响应较慢，设置结果暂时无法确认。请勿重复提交；可以关闭窗口，稍后重新打开即可核对。", true); return; }
                RegistrationResult result = await writeTask;
                bool refreshed = await RefreshStateAsync(false, true);
                if (!refreshed && result.Status == RegistrationStatus.Verified)
                    ShowActive(new PlanState { Kind = PlanKind.Active, Target = result.Target });
                if (result.Status == RegistrationStatus.Uncertain) ShowToast("已尝试保存计划，但暂时无法确认 Windows 中的实际状态。请重新打开程序核对：" + FormatTarget(result.Target), true);
                else if (result.Status == RegistrationStatus.RolledBack) ShowToast("旧版计划未能清理，因此没有保留新计划，避免出现两次休眠。原计划仍然有效。", true);
                else if (result.Status == RegistrationStatus.DuplicateRisk) ShowToast("Windows 中可能仍有两个休眠计划，请立即取消全部计划后重新设置。", true);
                else ShowToast(wasEdit ? "计划已更新：" + FormatTarget(result.Target) : "计划已保存到 Windows，现在可以关闭程序", false);
            }
            catch (Exception exception)
            {
                ShowFriendlyError("设置", exception);
                refreshAfterFailure = exception.Message.IndexOf("safely", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            finally { isBusy = false; SaveButton.Content = original; UpdatePreview(false); RunDeferredRefreshIfNeeded(); }
            if (refreshAfterFailure) await RefreshStateAsync(false, true);
        }

        private async Task CancelPlanAsync()
        {
            if (isBusy) return;
            if (HasPendingWrite()) { ShowToast("Windows 仍在确认上一次操作，请勿重复操作；完成后会自动刷新。", true); return; }
            string when = targetTime.HasValue ? FormatTarget(targetTime.Value) : "设定时间";
            string body = "将从 Windows 删除 " + when + " 的休眠计划。\r\n\r\n如果 Windows 已开始执行，可能来不及阻止本次休眠。";
            if (MessageBox.Show(body, "取消休眠计划？", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            try
            {
                isBusy = true; ++refreshGeneration; CancelPlanButton.Content = "正在取消…"; CancelPlanButton.IsEnabled = ModifyButton.IsEnabled = false;
                PlanState before = await ReadPlanStateAsync(true);
                if (before.Kind == PlanKind.AwaitingResult || before.Kind == PlanKind.Executing || (before.Kind == PlanKind.DuplicateRisk && before.AnyExecuting))
                { ShowActive(before); ShowToast("Windows 已开始处理休眠请求，当前计划不能再可靠取消。", true); return; }
                if (before.Kind != PlanKind.Active && before.Kind != PlanKind.Awaiting && before.Kind != PlanKind.Disabled && before.Kind != PlanKind.DuplicateRisk)
                { ShowHistory(before); ShowToast("计划已经结束，已保留执行记录。", false); return; }
                bool duplicate = before.Kind == PlanKind.DuplicateRisk;
                Task<RemovalResult> writeTask = RunScheduler(delegate(SchedulerManager manager) { return manager.RemoveOwnedPlan(true, duplicate); });
                if (!await WaitForWriteAsync(writeTask))
                { ShowToast("Windows 响应较慢，取消结果暂时无法确认。请勿重复操作；可以关闭窗口，稍后重新打开即可核对。", true); return; }
                RemovalResult result = await writeTask;
                bool refreshed = await RefreshStateAsync(false, true);
                if (!refreshed && result.Removed > 0 && result.Failed.Count == 0 && result.Conflicts.Count == 0 && result.Blocked.Count == 0)
                    ShowEditor(false);
                if (result.Blocked.Count > 0) ShowToast("Windows 已在同时启动或结束计划，无法再可靠取消；状态已重新核对。", true);
                else if (result.Failed.Count > 0) ShowToast("未能确认全部计划均已删除，仍可能有计划存在。请重新打开后核对。", true);
                else if (result.Conflicts.Count > 0) ShowToast("本工具的计划已删除；另有同名任务属于其他程序，为避免误删，已保留。", true);
                else if (result.Removed > 0) ShowToast("计划已从 Windows 删除。若休眠已在同时启动，本次操作可能来不及阻止。", false);
                else ShowToast("计划已经不存在，无需再次取消。", false);
            }
            catch (Exception exception) { ShowFriendlyError("取消", exception); }
            finally
            {
                isBusy = false; CancelPlanButton.Content = currentPlanKind == PlanKind.DuplicateRisk ? "取消全部计划" : "取消计划";
                CancelPlanButton.IsEnabled = mode == "Active" && currentPlanKind != PlanKind.AwaitingResult && currentPlanKind != PlanKind.Executing && !(currentPlanKind == PlanKind.DuplicateRisk && currentAnyExecuting);
                ModifyButton.IsEnabled = CanModifyCurrentPlan();
                RunDeferredRefreshIfNeeded();
            }
        }

        private async Task ClearRecordAsync()
        {
            if (isBusy) return;
            if (HasPendingWrite()) { ShowToast("Windows 仍在确认上一次操作，请勿重复操作；完成后会自动刷新。", true); return; }
            try
            {
                isBusy = true; ++refreshGeneration; ClearRecordButton.IsEnabled = false;
                PlanState state = await ReadPlanStateAsync(true);
                if (state.Kind == PlanKind.Active || state.Kind == PlanKind.Awaiting || state.Kind == PlanKind.AwaitingResult || state.Kind == PlanKind.Executing || state.Kind == PlanKind.Disabled || state.Kind == PlanKind.DuplicateRisk) throw new InvalidOperationException("活动计划不能作为历史记录清除");
                Task<RemovalResult> writeTask = RunScheduler(delegate(SchedulerManager manager) { return manager.RemoveOwnedPlan(false, true); });
                if (!await WaitForWriteAsync(writeTask))
                { ShowToast("Windows 响应较慢，清除结果暂时无法确认。请勿重复操作；可以关闭窗口，稍后重新打开即可核对。", true); return; }
                RemovalResult result = await writeTask; await RefreshStateAsync(false, true);
                if (result.Failed.Count > 0) ShowToast("部分旧记录未能清理，请稍后重试。", true);
                else ShowToast(result.Removed > 0 ? "记录已清除。" : "记录已经不存在。", false);
            }
            catch (Exception exception) { ShowFriendlyError("清除", exception); }
            finally { isBusy = false; ClearRecordButton.IsEnabled = true; RunDeferredRefreshIfNeeded(); }
        }

        private async Task EnableHibernateAsync()
        {
            if (isBusy) return;
            if (HasPendingWrite()) { ShowToast("Windows 仍在完成上一次系统操作，请勿重复提交；完成后会自动刷新。", true); return; }
            if (MessageBox.Show("启用休眠需要 Windows 管理员许可，是否继续？", "启用休眠", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            try
            {
                isBusy = true; ++refreshGeneration; EnableHibernateButton.IsEnabled = ActiveEnableButton.IsEnabled = false;
                EnableHibernateButton.Content = ActiveEnableButton.Content = "等待 Windows…";
                var info = new ProcessStartInfo(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "powercfg.exe"), "/hibernate on")
                { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
                Task<int> writeTask = Task.Run(delegate { using (Process process = Process.Start(info)) { process.WaitForExit(); return process.ExitCode; } });
                if (!await WaitForWriteAsync(writeTask, true))
                { ShowToast("Windows 响应较慢，启用结果暂时无法确认。请勿重复操作；可以关闭窗口，稍后重新打开即可核对。", true); return; }
                int exitCode = await writeTask;
                if (exitCode == 0) { await RefreshStateAsync(true); ShowToast(availability.Available ? "休眠已启用。" : "Windows 已完成操作，但休眠仍不可用，请检查系统策略。", !availability.Available); }
                else ShowToast("没有启用成功，可能受系统策略限制。", true);
            }
            catch { ShowToast("操作已取消，系统设置没有更改。", true); }
            finally
            {
                isBusy = false; EnableHibernateButton.IsEnabled = ActiveEnableButton.IsEnabled = true;
                EnableHibernateButton.Content = ActiveEnableButton.Content = "启用休眠";
                RunDeferredRefreshIfNeeded();
            }
        }

        private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (isBusy && e.Key == Key.Escape)
            {
                ShowToast("Windows 正在完成当前操作，请稍候。", true); e.Handled = true; return;
            }
            if (e.Key == Key.Escape) { if (mode == "Edit") await RefreshStateAsync(false); else Close(); e.Handled = true; }
            else if (e.Key == Key.Enter && (mode == "New" || (mode == "Edit" && editDirty)) && (e.OriginalSource == AmountInput || e.OriginalSource is TextBox))
            { await SavePlanAsync(); e.Handled = true; }
        }
    }
}

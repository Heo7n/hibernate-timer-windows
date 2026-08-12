$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework
Add-Type -AssemblyName PresentationCore
Add-Type -AssemblyName WindowsBase

if (-not ('CodexTools.PowerCapabilities' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

namespace CodexTools {
    public static class PowerCapabilities {
        [DllImport("powrprof.dll")]
        private static extern uint CallNtPowerInformation(
            int informationLevel,
            IntPtr inputBuffer,
            uint inputBufferLength,
            IntPtr outputBuffer,
            uint outputBufferLength);

        public static byte[] Read() {
            const int bufferLength = 256;
            IntPtr buffer = Marshal.AllocHGlobal(bufferLength);
            try {
                for (int i = 0; i < bufferLength; i++) Marshal.WriteByte(buffer, i, 0);
                uint status = CallNtPowerInformation(4, IntPtr.Zero, 0, buffer, bufferLength);
                if (status != 0) throw new InvalidOperationException("Windows power capability query failed: " + status);
                byte[] result = new byte[bufferLength];
                Marshal.Copy(buffer, result, 0, bufferLength);
                return result;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }
}
'@
}

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$userSid = $identity.User.Value
$safeSid = $userSid -replace '[^A-Za-z0-9_-]', '_'
$taskName = 'Codex_Hibernate_Timer_' + $safeSid
$legacyTaskName = 'Codex_Hibernate_Timer'
$taskDescription = 'CodexTools 定时休眠计划 | ' + $userSid
$script:targetTime = $null
$script:activeTaskName = $null
$script:mode = 'Loading'
$script:editingExisting = $false
$script:suppressInputEvents = $false
$script:availability = $null
$script:availabilityCheckedAt = [datetime]::MinValue
$script:schedulerService = $null
$script:schedulerFolder = $null
$script:isBusy = $false
$script:toastToken = 0
$script:toastTimer = $null
$script:lastPlanState = $null
$script:editDirty = $false
$script:enableProcess = $null
$script:enablePollTimer = $null

$created = $false
$mutex = New-Object Threading.Mutex($true, ('Global\CodexHibernateTimerUI_' + $safeSid), [ref]$created)
if (-not $created) {
    [System.Windows.MessageBox]::Show('定时休眠窗口已经打开。', '定时休眠') | Out-Null
    exit
}

$xaml = @'
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Title="定时休眠" Width="470" SizeToContent="Height"
        MinWidth="420" MaxWidth="620" MinHeight="250" MaxHeight="760" WindowStartupLocation="CenterScreen"
        ResizeMode="CanResizeWithGrip" Background="#F6F7F9"
        FontFamily="Segoe UI Variable Text,Microsoft YaHei UI,Segoe UI"
        TextOptions.TextFormattingMode="Display" UseLayoutRounding="True"
        SnapsToDevicePixels="True">
    <Window.Icon>
        <DrawingImage>
            <DrawingImage.Drawing>
                <DrawingGroup>
                    <GeometryDrawing Brush="#2563EB" Geometry="M8,0 A8,8 0 1 1 7.99,0"/>
                    <GeometryDrawing Brush="White" Geometry="M7,3 L9,3 L9,8 L13,10 L12,12 L7,9 Z"/>
                </DrawingGroup>
            </DrawingImage.Drawing>
        </DrawingImage>
    </Window.Icon>
    <Window.Resources>
        <Storyboard x:Key="ToastIn">
            <DoubleAnimation Storyboard.TargetName="Toast" Storyboard.TargetProperty="Opacity" From="0" To="1" Duration="0:0:0.15"/>
        </Storyboard>
        <SolidColorBrush x:Key="Primary" Color="#2563EB"/>
        <SolidColorBrush x:Key="PrimaryHover" Color="#1D4ED8"/>
        <SolidColorBrush x:Key="PrimaryPressed" Color="#1E40AF"/>
        <SolidColorBrush x:Key="TextMain" Color="#171A21"/>
        <SolidColorBrush x:Key="TextMuted" Color="#667085"/>
        <SolidColorBrush x:Key="Border" Color="#E4E7EC"/>

        <Style x:Key="PrimaryButton" TargetType="Button">
            <Setter Property="MinHeight" Value="48"/>
            <Setter Property="Padding" Value="18,0"/>
            <Setter Property="Background" Value="{StaticResource Primary}"/>
            <Setter Property="Foreground" Value="White"/>
            <Setter Property="FontSize" Value="14"/>
            <Setter Property="FontWeight" Value="SemiBold"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="BorderThickness" Value="0"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="Button">
                        <Border x:Name="Bd" Background="{TemplateBinding Background}" CornerRadius="8">
                            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Bd" Property="Background" Value="{StaticResource PrimaryHover}"/></Trigger>
                            <Trigger Property="IsPressed" Value="True"><Setter TargetName="Bd" Property="Background" Value="{StaticResource PrimaryPressed}"/></Trigger>
                            <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Bd" Property="Opacity" Value="0.45"/></Trigger>
                            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Bd" Property="BorderBrush" Value="#93C5FD"/><Setter TargetName="Bd" Property="BorderThickness" Value="2"/></Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <Style x:Key="OutlineButton" TargetType="Button">
            <Setter Property="MinHeight" Value="44"/>
            <Setter Property="Padding" Value="16,0"/>
            <Setter Property="Background" Value="White"/>
            <Setter Property="Foreground" Value="#344054"/>
            <Setter Property="BorderBrush" Value="{StaticResource Border}"/>
            <Setter Property="BorderThickness" Value="1"/>
            <Setter Property="FontSize" Value="14"/>
            <Setter Property="FontWeight" Value="SemiBold"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="Button">
                        <Border x:Name="Bd" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="8">
                            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Bd" Property="Background" Value="#F9FAFB"/><Setter TargetName="Bd" Property="BorderBrush" Value="#98A2B3"/></Trigger>
                            <Trigger Property="IsPressed" Value="True"><Setter TargetName="Bd" Property="Background" Value="#F2F4F7"/></Trigger>
                            <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Bd" Property="Opacity" Value="0.45"/></Trigger>
                            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Bd" Property="BorderBrush" Value="{StaticResource Primary}"/><Setter TargetName="Bd" Property="BorderThickness" Value="2"/></Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <Style x:Key="DangerButton" TargetType="Button" BasedOn="{StaticResource OutlineButton}">
            <Setter Property="Foreground" Value="#B42318"/>
        </Style>

        <Style x:Key="PresetChoice" TargetType="RadioButton">
            <Setter Property="MinHeight" Value="42"/>
            <Setter Property="Margin" Value="4"/>
            <Setter Property="Foreground" Value="#344054"/>
            <Setter Property="FontSize" Value="13"/>
            <Setter Property="FontWeight" Value="SemiBold"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="RadioButton">
                        <Border x:Name="Bd" Background="White" BorderBrush="{StaticResource Border}" BorderThickness="1" CornerRadius="8">
                            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Bd" Property="BorderBrush" Value="#98A2B3"/></Trigger>
                            <Trigger Property="IsChecked" Value="True"><Setter TargetName="Bd" Property="Background" Value="#EFF6FF"/><Setter TargetName="Bd" Property="BorderBrush" Value="{StaticResource Primary}"/><Setter TargetName="Bd" Property="BorderThickness" Value="2"/><Setter Property="Foreground" Value="#1D4ED8"/></Trigger>
                            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Bd" Property="BorderBrush" Value="{StaticResource Primary}"/><Setter TargetName="Bd" Property="BorderThickness" Value="2"/></Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <Style x:Key="InputBox" TargetType="TextBox">
            <Setter Property="MinHeight" Value="44"/>
            <Setter Property="Padding" Value="14,0"/>
            <Setter Property="FontSize" Value="16"/>
            <Setter Property="VerticalContentAlignment" Value="Center"/>
            <Setter Property="Background" Value="White"/>
            <Setter Property="BorderBrush" Value="{StaticResource Border}"/>
            <Setter Property="BorderThickness" Value="1"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="TextBox">
                        <Border x:Name="Bd" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="8">
                            <ScrollViewer x:Name="PART_ContentHost" Margin="{TemplateBinding Padding}" VerticalAlignment="Center"/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Bd" Property="BorderBrush" Value="{StaticResource Primary}"/><Setter TargetName="Bd" Property="BorderThickness" Value="2"/></Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
    </Window.Resources>

    <Grid>
    <ScrollViewer VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Disabled" Focusable="False">
    <Border Padding="24,18,24,18">
        <StackPanel>
            <TextBlock Text="定时休眠" FontSize="19" FontWeight="SemiBold" Foreground="{StaticResource TextMain}"/>
            <TextBlock x:Name="HeaderHint" Text="设置后可以关闭此窗口" Margin="0,3,0,0" FontSize="12" Foreground="{StaticResource TextMuted}"/>

            <Border x:Name="UnavailableView" Visibility="Collapsed" Margin="0,22,0,0" Padding="18" Background="#FFFBEB" BorderBrush="#FDE68A" BorderThickness="1" CornerRadius="12">
                <StackPanel>
                    <TextBlock x:Name="UnavailableTitle" Text="尚未启用休眠" Focusable="True" TextWrapping="Wrap" FontSize="16" FontWeight="SemiBold" Foreground="#92400E"/>
                    <TextBlock x:Name="UnavailableBody" Margin="0,8,0,0" TextWrapping="Wrap" FontSize="13" LineHeight="20" Foreground="#78350F"/>
                    <Button x:Name="EnableHibernateButton" Content="启用休眠" Style="{StaticResource PrimaryButton}" Margin="0,18,0,0"/>
                    <Button x:Name="RecheckButton" Content="重新检测" Style="{StaticResource OutlineButton}" Margin="0,10,0,0"/>
                </StackPanel>
            </Border>

            <Border x:Name="EditorView" Visibility="Collapsed" Margin="0,16,0,0" Padding="20" Background="White" BorderBrush="{StaticResource Border}" BorderThickness="1" CornerRadius="12">
            <StackPanel>
                <TextBlock x:Name="EditorTitle" Text="多久后休眠？" HorizontalAlignment="Center" FontSize="20" FontWeight="SemiBold" Foreground="{StaticResource TextMain}"/>
                <TextBlock x:Name="EditorSubtitle" Text="选择常用时长，或在下方自定义" Margin="0,5,0,0" HorizontalAlignment="Center" FontSize="12" Foreground="{StaticResource TextMuted}"/>
                <TextBlock x:Name="CurrentPlanText" Visibility="Collapsed" Margin="0,6,0,0" HorizontalAlignment="Center" FontSize="12" Foreground="{StaticResource TextMuted}"/>

                <Border Margin="0,18,0,0" Padding="4" Background="#F2F4F7" CornerRadius="10">
                <Grid>
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="*"/><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/>
                    </Grid.ColumnDefinitions>
                    <RadioButton x:Name="Preset30" Grid.Column="0" Content="30 分钟" GroupName="DurationPreset" Style="{StaticResource PresetChoice}"/>
                    <RadioButton x:Name="Preset60" Grid.Column="1" Content="1 小时" GroupName="DurationPreset" Style="{StaticResource PresetChoice}"/>
                    <RadioButton x:Name="Preset120" Grid.Column="2" Content="2 小时" GroupName="DurationPreset" Style="{StaticResource PresetChoice}"/>
                    <RadioButton x:Name="Preset240" Grid.Column="3" Content="4 小时" GroupName="DurationPreset" Style="{StaticResource PresetChoice}"/>
                </Grid>
                </Border>

                <TextBlock Text="自定义时长" Margin="0,18,0,7" FontSize="12" FontWeight="SemiBold" Foreground="#475467"/>
                <Grid>
                    <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="10"/><ColumnDefinition Width="138"/></Grid.ColumnDefinitions>
                    <TextBox x:Name="AmountInput" Grid.Column="0" Text="2" MaxLength="10" Style="{StaticResource InputBox}" AutomationProperties.Name="等待时长" AutomationProperties.HelpText="输入 1 分钟到 720 小时之间的数值"/>
                    <ComboBox x:Name="UnitInput" Grid.Column="2" MinHeight="44" Padding="12,0" FontSize="14" VerticalContentAlignment="Center" SelectedIndex="1" AutomationProperties.Name="时间单位">
                        <ComboBoxItem Content="分钟"/><ComboBoxItem Content="小时"/>
                    </ComboBox>
                </Grid>
                <TextBlock x:Name="ValidationText" Visibility="Collapsed" Margin="0,6,0,0" TextWrapping="Wrap" FontSize="12" Foreground="#B42318" AutomationProperties.LiveSetting="Assertive"/>
                <Border Margin="0,14,0,0" Padding="12,10" Background="#F8FAFC" BorderBrush="#E2E8F0" BorderThickness="1" CornerRadius="8">
                    <TextBlock x:Name="PreviewText" HorizontalAlignment="Center" FontSize="14" FontWeight="SemiBold" Foreground="#334155"/>
                </Border>

                <Grid Margin="0,14,0,0">
                    <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition x:Name="BackGap" Width="0"/><ColumnDefinition x:Name="BackColumn" Width="0"/></Grid.ColumnDefinitions>
                    <Button x:Name="SaveButton" Grid.Column="0" Content="开始计划" Style="{StaticResource PrimaryButton}"/>
                    <Button x:Name="BackButton" Grid.Column="2" Content="返回" Style="{StaticResource OutlineButton}" Visibility="Collapsed"/>
                </Grid>
            </StackPanel>
            </Border>

            <StackPanel x:Name="ActiveView" Visibility="Collapsed" Margin="0,22,0,0">
                <Border Padding="18" Background="White" BorderBrush="{StaticResource Border}" BorderThickness="1" CornerRadius="12">
                    <StackPanel>
                        <StackPanel Orientation="Horizontal">
                            <Ellipse x:Name="ActiveDot" Width="8" Height="8" Fill="#16A34A" Margin="0,0,8,0"/>
                        <TextBlock x:Name="ActiveStatus" Text="计划已生效" Focusable="True" FontSize="12" FontWeight="SemiBold" Foreground="#15803D" AutomationProperties.LiveSetting="Polite"/>
                        </StackPanel>
                        <TextBlock x:Name="CountdownText" Text="01:59:42" Margin="0,14,0,0" FontFamily="Consolas" FontSize="34" FontWeight="SemiBold" Foreground="{StaticResource TextMain}"/>
                        <TextBlock x:Name="CountdownUnitText" Text="时 : 分 : 秒" Margin="2,1,0,0" FontSize="11" Foreground="{StaticResource TextMuted}"/>
                        <TextBlock x:Name="TargetTimeText" Margin="0,8,0,0" FontSize="14" Foreground="#344054"/>
                        <TextBlock Text="锁屏、关闭窗口后仍有效" Margin="0,6,0,0" FontSize="12" Foreground="{StaticResource TextMuted}"/>
                    </StackPanel>
                </Border>
                <Border x:Name="ActiveAvailabilityPanel" Visibility="Collapsed" Margin="0,12,0,0" Padding="12" Background="#FFFBEB" BorderBrush="#FDE68A" BorderThickness="1" CornerRadius="8">
                    <StackPanel>
                        <TextBlock x:Name="ActiveAvailabilityText" TextWrapping="Wrap" FontSize="12" LineHeight="18" Foreground="#78350F"/>
                        <Grid Margin="0,10,0,0">
                            <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="8"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
                            <Button x:Name="ActiveEnableButton" Grid.Column="0" Content="启用休眠" Style="{StaticResource PrimaryButton}"/>
                            <Button x:Name="ActiveRecheckButton" Grid.Column="2" Content="重新检测" Style="{StaticResource OutlineButton}"/>
                        </Grid>
                    </StackPanel>
                </Border>
                <Grid Margin="0,14,0,0">
                    <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="10"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
                    <Button x:Name="ModifyButton" Grid.Column="0" Content="修改时间" Style="{StaticResource OutlineButton}" BorderBrush="#93C5FD" Foreground="#1D4ED8"/>
                    <Button x:Name="CancelPlanButton" Grid.Column="2" Content="取消计划" Style="{StaticResource DangerButton}"/>
                </Grid>
            </StackPanel>

            <StackPanel x:Name="HistoryView" Visibility="Collapsed" Margin="0,22,0,0">
                <Border x:Name="HistoryCard" Padding="18" Background="White" BorderBrush="{StaticResource Border}" BorderThickness="1" CornerRadius="12">
                    <StackPanel>
                        <TextBlock x:Name="HistoryStatus" Focusable="True" FontSize="12" FontWeight="SemiBold" AutomationProperties.LiveSetting="Polite"/>
                        <TextBlock x:Name="HistoryTitle" Margin="0,10,0,0" FontSize="18" FontWeight="SemiBold" Foreground="{StaticResource TextMain}"/>
                        <TextBlock x:Name="HistoryBody" Margin="0,7,0,0" TextWrapping="Wrap" FontSize="13" LineHeight="20" Foreground="{StaticResource TextMuted}"/>
                    </StackPanel>
                </Border>
                <Grid Margin="0,14,0,0">
                    <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="10"/><ColumnDefinition Width="128"/></Grid.ColumnDefinitions>
                    <Button x:Name="NewPlanButton" Grid.Column="0" Content="设置新计划" Style="{StaticResource PrimaryButton}"/>
                    <Button x:Name="ClearRecordButton" Grid.Column="2" Content="清除记录" Style="{StaticResource OutlineButton}"/>
                </Grid>
            </StackPanel>

            <StackPanel x:Name="ConditionsExpander" Margin="0,12,0,0">
                <Button x:Name="ConditionsToggle" Content="ⓘ  使用限制" HorizontalAlignment="Left" Padding="0" Background="Transparent" BorderThickness="0" Foreground="{StaticResource TextMuted}" FontSize="12" Cursor="Hand" AutomationProperties.Name="使用限制，已折叠"/>
                <Border x:Name="ConditionsPanel" Visibility="Collapsed" Margin="0,8,0,0" Padding="12,10" Background="#F2F4F7" CornerRadius="8">
                    <TextBlock TextWrapping="Wrap" FontSize="12" LineHeight="18" Foreground="{StaticResource TextMuted}"
                               Text="锁屏和关闭窗口后仍有效。关机或注销时不会执行；睡眠中能否按时唤醒取决于 Windows 电源设置。错过后不会立即补执行。"/>
                </Border>
            </StackPanel>
        </StackPanel>
    </Border>
    </ScrollViewer>
        <Border x:Name="Toast" Visibility="Collapsed" Opacity="0" IsHitTestVisible="False" VerticalAlignment="Top" HorizontalAlignment="Center" MaxWidth="390" Margin="12,12,12,0" Padding="14,10" Background="#F0FDF4" BorderBrush="#BBF7D0" BorderThickness="1" CornerRadius="9" Panel.ZIndex="20" AutomationProperties.LiveSetting="Assertive">
            <Border.Effect><DropShadowEffect BlurRadius="14" ShadowDepth="3" Opacity="0.18"/></Border.Effect>
            <TextBlock x:Name="ToastText" HorizontalAlignment="Center" FontSize="12" FontWeight="SemiBold" Foreground="#166534" TextWrapping="Wrap"/>
        </Border>
    </Grid>
</Window>
'@

$xml = New-Object Xml.XmlDocument
$xml.PreserveWhitespace = $true
$xml.LoadXml($xaml)
$reader = New-Object Xml.XmlNodeReader $xml
$window = [Windows.Markup.XamlReader]::Load($reader)
$iconPath = Join-Path $PSScriptRoot 'hibernate-timer.ico'
if (Test-Path -LiteralPath $iconPath) {
    try { $window.Icon = [Windows.Media.Imaging.BitmapFrame]::Create([Uri]::new($iconPath)) } catch { }
}

function W([string]$name) { $window.FindName($name) }

$headerHint = W 'HeaderHint'
$unavailableView = W 'UnavailableView'
$unavailableTitle = W 'UnavailableTitle'
$unavailableBody = W 'UnavailableBody'
$enableHibernateButton = W 'EnableHibernateButton'
$recheckButton = W 'RecheckButton'
$editorView = W 'EditorView'
$editorTitle = W 'EditorTitle'
$editorSubtitle = W 'EditorSubtitle'
$currentPlanText = W 'CurrentPlanText'
$preset30 = W 'Preset30'
$preset60 = W 'Preset60'
$preset120 = W 'Preset120'
$preset240 = W 'Preset240'
$amountInput = W 'AmountInput'
$unitInput = W 'UnitInput'
$validationText = W 'ValidationText'
$previewText = W 'PreviewText'
$saveButton = W 'SaveButton'
$backButton = W 'BackButton'
$backGap = W 'BackGap'
$backColumn = W 'BackColumn'
$activeView = W 'ActiveView'
$activeStatus = W 'ActiveStatus'
$activeDot = W 'ActiveDot'
$countdownText = W 'CountdownText'
$countdownUnitText = W 'CountdownUnitText'
$targetTimeText = W 'TargetTimeText'
$activeAvailabilityPanel = W 'ActiveAvailabilityPanel'
$activeAvailabilityText = W 'ActiveAvailabilityText'
$activeEnableButton = W 'ActiveEnableButton'
$activeRecheckButton = W 'ActiveRecheckButton'
$modifyButton = W 'ModifyButton'
$cancelPlanButton = W 'CancelPlanButton'
$historyView = W 'HistoryView'
$historyCard = W 'HistoryCard'
$historyStatus = W 'HistoryStatus'
$historyTitle = W 'HistoryTitle'
$historyBody = W 'HistoryBody'
$newPlanButton = W 'NewPlanButton'
$clearRecordButton = W 'ClearRecordButton'
$toast = W 'Toast'
$toastText = W 'ToastText'
$conditionsExpander = W 'ConditionsExpander'
$conditionsToggle = W 'ConditionsToggle'
$conditionsPanel = W 'ConditionsPanel'
$presetControls = @($preset30, $preset60, $preset120, $preset240)

function Visible($control, [bool]$show) {
    $control.Visibility = if ($show) { [Windows.Visibility]::Visible } else { [Windows.Visibility]::Collapsed }
}

function Format-Target([datetime]$time) {
    $today = (Get-Date).Date
    if ($time.Date -eq $today) { return ('今天 {0:HH:mm}' -f $time) }
    if ($time.Date -eq $today.AddDays(1)) { return ('明天 {0:HH:mm}' -f $time) }
    return ('{0:MM月dd日 HH:mm}' -f $time)
}

function Format-Countdown([timespan]$left) {
    $seconds = [Math]::Max(0, [Math]::Ceiling($left.TotalSeconds))
    [int]$days = [Math]::Floor($seconds / 86400)
    [int]$hours = [Math]::Floor(($seconds % 86400) / 3600)
    [int]$minutes = [Math]::Floor(($seconds % 3600) / 60)
    [int]$secs = $seconds % 60
    if ($days -gt 0) { return ('{0} 天 {1:D2}:{2:D2}:{3:D2}' -f $days, $hours, $minutes, $secs) }
    if ($seconds -ge 3600) { return ('{0:D2}:{1:D2}:{2:D2}' -f [int][Math]::Floor($seconds / 3600), $minutes, $secs) }
    return ('{0:D2}:{1:D2}' -f [int][Math]::Floor($seconds / 60), $secs)
}

function Get-HibernateAvailability([bool]$force = $false) {
    if (-not $force -and $script:availability -and ((Get-Date) - $script:availabilityCheckedAt).TotalMinutes -lt 5) {
        return $script:availability
    }
    $result = [ordered]@{ Available = $false; CanEnable = $false; Kind = 'Unknown'; Message = '请稍后重试。' }
    try {
        # Query the Windows API directly; parsing powercfg text breaks on other UI languages.
        $capabilities = [CodexTools.PowerCapabilities]::Read()
        $supportsS4 = ($capabilities.Length -gt 8 -and $capabilities[6] -ne 0)
        $hiberFilePresent = ($capabilities.Length -gt 8 -and $capabilities[8] -ne 0)
        if ($supportsS4 -and $hiberFilePresent) {
            $result.Available = $true
            $result.Kind = 'Available'
            $result.Message = '休眠可用'
        } elseif (-not $hiberFilePresent) {
            $result.CanEnable = $true
            $result.Kind = 'Disabled'
            $result.Message = '启用后即可使用定时休眠。Windows 会请求管理员许可。'
        } else {
            $result.Kind = 'Unsupported'
            $result.Message = 'Windows 报告休眠受硬件或系统策略限制。'
        }
    } catch {
        $result.Kind = 'Unknown'
        $result.Message = '暂时无法检查 Windows 的休眠功能，请稍后重试。'
    }
    $script:availabilityCheckedAt = Get-Date
    $script:availability = [pscustomobject]$result
    return $script:availability
}

function Reset-SchedulerConnection {
    foreach ($item in @($script:schedulerFolder, $script:schedulerService)) {
        if ($item) {
            try { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($item) } catch { }
        }
    }
    $script:schedulerFolder = $null
    $script:schedulerService = $null
}

function Get-SchedulerFolder([bool]$force = $false) {
    if ($force) { Reset-SchedulerConnection }
    if ($script:schedulerFolder) { return $script:schedulerFolder }
    $script:schedulerService = New-Object -ComObject 'Schedule.Service'
    $script:schedulerService.Connect()
    $script:schedulerFolder = $script:schedulerService.GetFolder('\')
    return $script:schedulerFolder
}

function Convert-RegisteredTask([string]$name, $registered) {
    $definition = $registered.Definition
    $actionCount = [int]$definition.Actions.Count
    $triggerCount = [int]$definition.Triggers.Count
    $action = if ($actionCount -gt 0) { $definition.Actions.Item(1) } else { $null }
    $trigger = if ($triggerCount -gt 0) { $definition.Triggers.Item(1) } else { $null }
        $stateName = switch ([int]$registered.State) {
            1 { 'Disabled' }
            2 { 'Queued' }
            3 { 'Ready' }
            4 { 'Running' }
            default { 'Unknown' }
        }
        $taskView = [pscustomobject]@{
            State = $stateName
            Description = [string]$definition.RegistrationInfo.Description
            ActionCount = $actionCount
            TriggerCount = $triggerCount
            Actions = [pscustomobject]@{
                Execute = if ($action) { [string]$action.Path } else { '' }
                Arguments = if ($action) { [string]$action.Arguments } else { '' }
                Type = if ($action) { [int]$action.Type } else { -1 }
            }
            Principal = [pscustomobject]@{ UserId = [string]$definition.Principal.UserId }
            Triggers = [pscustomobject]@{
                StartBoundary = if ($trigger) { [string]$trigger.StartBoundary } else { '' }
                Type = if ($trigger) { [int]$trigger.Type } else { -1 }
            }
        }
        $infoView = [pscustomobject]@{
            NextRunTime = [datetime]$registered.NextRunTime
            LastRunTime = [datetime]$registered.LastRunTime
            LastTaskResult = [int]$registered.LastTaskResult
            NumberOfMissedRuns = [int]$registered.NumberOfMissedRuns
        }
    return [pscustomobject]@{ Name = $name; Task = $taskView; Info = $infoView; RegisteredTask = $registered }
}

function Get-TaskSnapshot([string]$name) {
    for ($attempt = 0; $attempt -lt 2; $attempt++) {
        try {
            $registered = (Get-SchedulerFolder).GetTask('\' + $name)
            if (-not $registered) { return $null }
            return Convert-RegisteredTask $name $registered
        } catch {
            if ($_.Exception.HResult -eq -2147024894) { return $null }
            if ($attempt -eq 0) { Reset-SchedulerConnection; continue }
            throw
        }
    }
}

function Convert-AccountToSid([string]$account) {
    if ([string]::IsNullOrWhiteSpace($account)) { return $null }
    try { return (New-Object Security.Principal.SecurityIdentifier($account)).Value } catch { }
    try { return (New-Object Security.Principal.NTAccount($account)).Translate([Security.Principal.SecurityIdentifier]).Value } catch { return $null }
}

function Test-OwnedSnapshot($snapshot, [bool]$legacy = $false) {
    if (-not $snapshot) { return $false }
    try {
        $task = $snapshot.Task
        $expectedAction = [IO.Path]::GetFullPath((Join-Path $env:SystemRoot 'System32\shutdown.exe'))
        $actualAction = [IO.Path]::GetFullPath([string]$task.Actions.Execute)
        if ($task.ActionCount -ne 1 -or $task.TriggerCount -ne 1) { return $false }
        if ($task.Actions.Type -ne 0 -or $task.Triggers.Type -ne 1) { return $false }
        try { $null = [datetime]$task.Triggers.StartBoundary } catch { return $false }
        if ((Convert-AccountToSid ([string]$task.Principal.UserId)) -ne $userSid) { return $false }
        if ($actualAction -ine $expectedAction -or ([string]$task.Actions.Arguments).Trim() -ne '/h') { return $false }
        if (-not $legacy -and $task.Description -notin @($taskDescription, '当前用户设置的定时休眠')) { return $false }
        return $true
    } catch { return $false }
}

function Get-OwnedSnapshot([string]$name, [bool]$legacy = $false) {
    $snapshot = Get-TaskSnapshot $name
    if (-not $snapshot) { return $null }
    if (-not (Test-OwnedSnapshot $snapshot $legacy)) { throw 'Task ownership conflict' }
    return $snapshot
}

function Get-OwnedLegacySnapshot {
    $snapshot = Get-TaskSnapshot $legacyTaskName
    if ($snapshot -and (Test-OwnedSnapshot $snapshot $true)) { return $snapshot }
    return $null
}

function Get-CurrentSnapshot {
    $snapshot = Get-OwnedSnapshot $taskName
    if (-not $snapshot) { $snapshot = Get-OwnedLegacySnapshot }
    return $snapshot
}

function Get-PlanState {
    $snapshot = Get-CurrentSnapshot
    if (-not $snapshot) { return [pscustomobject]@{ Kind = 'None'; Snapshot = $null } }
    $task = $snapshot.Task
    $info = $snapshot.Info
    $start = $null
    try { $start = [datetime]$task.Triggers.StartBoundary } catch { }
    $target = if ($info.NextRunTime.Year -gt 2000) { $info.NextRunTime } else { $start }
    if ($task.State -eq 'Disabled') { return [pscustomobject]@{ Kind = 'Disabled'; Snapshot = $snapshot; Target = $target } }
    if ($info.NextRunTime.Year -gt 2000 -and $info.NextRunTime -gt (Get-Date)) {
        return [pscustomobject]@{ Kind = 'Active'; Snapshot = $snapshot; Target = $info.NextRunTime }
    }
    if ($task.State -in @('Running', 'Queued')) {
        return [pscustomobject]@{ Kind = 'Executing'; Snapshot = $snapshot; Target = $target }
    }
    # Updating a task preserves its old LastRunTime. Accept it only when it
    # plausibly belongs to the current trigger; otherwise the new plan may be
    # falsely reported as completed.
    $lastRunBelongsToThisPlan = ($start -and $info.LastRunTime.Year -gt 2000 -and $info.LastRunTime -ge $start.AddMinutes(-2))
    if ($lastRunBelongsToThisPlan) {
        $kind = if ($info.LastTaskResult -eq 0) { 'Completed' } else { 'Failed' }
        return [pscustomobject]@{ Kind = $kind; Snapshot = $snapshot; LastRun = $info.LastRunTime; Result = $info.LastTaskResult }
    }
    if ($info.NumberOfMissedRuns -gt 0 -or ($start -and $start -lt (Get-Date))) {
        return [pscustomobject]@{ Kind = 'Missed'; Snapshot = $snapshot }
    }
    return [pscustomobject]@{ Kind = 'Expired'; Snapshot = $snapshot }
}

function Show-Toast([string]$text, [string]$kind = 'Success') {
    $script:toastToken++
    $token = $script:toastToken
    if ($script:toastTimer) { $script:toastTimer.Stop() }
    $toastText.Text = $text
    if ($kind -eq 'Error') {
        $toast.Background = [Windows.Media.BrushConverter]::new().ConvertFromString('#FEF3F2')
        $toast.BorderBrush = [Windows.Media.BrushConverter]::new().ConvertFromString('#FECDCA')
        $toastText.Foreground = [Windows.Media.BrushConverter]::new().ConvertFromString('#B42318')
    } else {
        $toast.Background = [Windows.Media.BrushConverter]::new().ConvertFromString('#F0FDF4')
        $toast.BorderBrush = [Windows.Media.BrushConverter]::new().ConvertFromString('#BBF7D0')
        $toastText.Foreground = [Windows.Media.BrushConverter]::new().ConvertFromString('#166534')
    }
    Visible $toast $true
    $toast.Opacity = 1
    $displaySeconds = if ($kind -eq 'Error') { 4 } else { 2.2 }
    $toastTimer = New-Object Windows.Threading.DispatcherTimer
    $toastTimer.Interval = [timespan]::FromSeconds($displaySeconds)
    $toastTimer.Add_Tick({
        $toastTimer.Stop()
        if ($token -eq $script:toastToken) { Visible $toast $false }
    }.GetNewClosure())
    $script:toastTimer = $toastTimer
    $toastTimer.Start()
}

function Show-FriendlyError([string]$operation, $exception) {
    $text = [string]$exception.Message
    if ($text -match 'Access.*denied|拒绝访问|0x80070005') { Show-Toast "${operation}失败：Windows 没有授予所需权限。" 'Error' }
    elseif ($text -match 'service|服务|0x80041315') { Show-Toast "${operation}失败：Windows 任务计划服务当前不可用。" 'Error' }
    elseif ($text -match 'Task ownership conflict') { Show-Toast "${operation}失败：发现同名的其他任务，为避免误删或覆盖，程序没有继续。" 'Error' }
    else {
        $detail = ($text -replace '[\r\n]+', ' ').Trim()
        if ($detail.Length -gt 90) { $detail = $detail.Substring(0, 90) + '…' }
        Show-Toast ("{0}失败：{1}" -f $operation, $detail) 'Error'
    }
}

function Clear-Presets {
    $script:suppressInputEvents = $true
    foreach ($control in $presetControls) { $control.IsChecked = $false }
    $script:suppressInputEvents = $false
}

function Try-GetMinutes([bool]$showError = $true) {
    $validationText.Text = ''
    Visible $validationText $false
    $normalized = ([string]$amountInput.Text).Trim().Replace(',', '.')
    $value = 0.0
    $valid = [double]::TryParse($normalized, [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$value)
    if (-not $valid -or $value -le 0) {
        if ($showError) {
            $validationText.Text = '请输入有效时长。'
            Visible $validationText $true
        }
        return $null
    }
    $minutes = if ($unitInput.SelectedIndex -eq 0) { $value } else { $value * 60 }
    if ($minutes -lt 1 -or $minutes -gt 43200) {
        if ($showError) {
            $validationText.Text = '可设置 1 分钟到 720 小时。'
            Visible $validationText $true
        }
        return $null
    }
    return [double]$minutes
}

function Update-Preview([bool]$showError = $false) {
    if ($script:suppressInputEvents) { return }
    $minutes = Try-GetMinutes $showError
    $saveButton.IsEnabled = ($null -ne $minutes -and (-not $script:editingExisting -or $script:editDirty))
    if ($null -eq $minutes) { $previewText.Text = ''; return }
    $target = (Get-Date).AddMinutes($minutes)
    $prefix = if ($script:editingExisting) { '更新后：' } else { '预计' }
    $previewText.Text = $prefix + (Format-Target $target) + ' 进入休眠'
}

function Set-Preset([int]$minutes, $control) {
    if ($script:suppressInputEvents) { return }
    $script:suppressInputEvents = $true
    if ($minutes -lt 60) {
        $unitInput.SelectedIndex = 0
        $amountInput.Text = [string]$minutes
    } else {
        $unitInput.SelectedIndex = 1
        $amountInput.Text = [string]($minutes / 60)
    }
    foreach ($item in $presetControls) { $item.IsChecked = ($item -eq $control) }
    $script:suppressInputEvents = $false
    $script:editDirty = $true
    Update-Preview
}

function Show-Unavailable {
    $window.MinHeight = 250
    $script:mode = 'Unavailable'
    Visible $unavailableView $true
    Visible $editorView $false
    Visible $activeView $false
    Visible $historyView $false
    Visible $conditionsExpander $false
    $headerHint.Text = 'Windows 休眠功能需要先准备好'
    if ($script:availability.Kind -eq 'PlanError') {
        $headerHint.Text = 'Windows 计划状态暂时无法读取'
        $unavailableTitle.Text = '暂时无法读取休眠计划'
        $unavailableBody.Text = $script:availability.Message
        Visible $enableHibernateButton $false
    } elseif ($script:availability.Kind -eq 'Disabled') {
        $unavailableTitle.Text = '尚未启用休眠'
        $unavailableBody.Text = $script:availability.Message
        Visible $enableHibernateButton $true
    } elseif ($script:availability.Kind -eq 'Unsupported') {
        $unavailableTitle.Text = '此电脑暂时无法休眠'
        $unavailableBody.Text = $script:availability.Message
        Visible $enableHibernateButton $false
    } else {
        $unavailableTitle.Text = '暂时无法检查休眠功能'
        $unavailableBody.Text = $script:availability.Message
        Visible $enableHibernateButton $false
    }
    $window.Dispatcher.BeginInvoke([Action]{ $unavailableTitle.Focus() | Out-Null }, [Windows.Threading.DispatcherPriority]::Background) | Out-Null
}

function Invoke-EnableHibernate {
    if ($script:isBusy) { return }
    $answer = [Windows.MessageBox]::Show('启用休眠需要 Windows 管理员许可，是否继续？', '启用休眠', [Windows.MessageBoxButton]::YesNo, [Windows.MessageBoxImage]::Information, [Windows.MessageBoxResult]::No)
    if ($answer -ne [Windows.MessageBoxResult]::Yes) { return }
    try {
        $script:isBusy = $true
        $enableHibernateButton.IsEnabled = $false
        $activeEnableButton.IsEnabled = $false
        $enableHibernateButton.Content = '等待 Windows…'
        $activeEnableButton.Content = '等待 Windows…'
        # Do not block the WPF thread while the elevated process is running.
        $script:enableProcess = Start-Process (Join-Path $env:SystemRoot 'System32\powercfg.exe') -ArgumentList '/hibernate on' -Verb RunAs -WindowStyle Hidden -PassThru
        if ($script:enablePollTimer) { $script:enablePollTimer.Stop() }
        $script:enablePollTimer = New-Object Windows.Threading.DispatcherTimer
        $script:enablePollTimer.Interval = [timespan]::FromMilliseconds(250)
        $script:enablePollTimer.Add_Tick({
            if (-not $script:enableProcess -or -not $script:enableProcess.HasExited) { return }
            $script:enablePollTimer.Stop()
            $exitCode = $script:enableProcess.ExitCode
            $script:enableProcess.Dispose()
            $script:enableProcess = $null
            $script:isBusy = $false
            $enableHibernateButton.IsEnabled = $true
            $activeEnableButton.IsEnabled = $true
            $enableHibernateButton.Content = '启用休眠'
            $activeEnableButton.Content = '启用休眠'
            if ($exitCode -eq 0) {
                Refresh-State $true
                if ($script:availability.Available) { Show-Toast '休眠已启用。' }
                else { Show-Toast 'Windows 已完成操作，但休眠仍不可用，请检查系统策略。' 'Error' }
            } else { Show-Toast '没有启用成功，可能受系统策略限制。' 'Error' }
        })
        $script:enablePollTimer.Start()
    } catch {
        $script:isBusy = $false
        $enableHibernateButton.IsEnabled = $true
        $activeEnableButton.IsEnabled = $true
        $enableHibernateButton.Content = '启用休眠'
        $activeEnableButton.Content = '启用休眠'
        Show-Toast '操作已取消，系统设置没有更改。' 'Error'
    }
}

function Show-Editor([bool]$editing = $false) {
    $window.MinHeight = 250
    $script:mode = if ($editing) { 'Edit' } else { 'New' }
    $script:editingExisting = $editing
    Visible $unavailableView $false
    Visible $editorView $true
    Visible $activeView $false
    Visible $historyView $false
    Visible $conditionsExpander $true
    $headerHint.Text = if ($editing) { '修改后会从现在重新计时' } else { '设置后可以关闭此窗口' }
    $editorTitle.Text = if ($editing) { '修改休眠时间' } else { '多久后休眠？' }
    $editorSubtitle.Text = if ($editing) { '选择新的等待时长' } else { '选择常用时长，或在下方自定义' }
    $saveButton.Content = if ($editing) { '保存修改' } else { '开始计划' }
    Visible $backButton $editing
    if ($editing) {
        $backGap.Width = New-Object Windows.GridLength(10)
        $backColumn.Width = New-Object Windows.GridLength(128)
        $currentPlanText.Text = '当前：' + (Format-Target $script:targetTime)
        Visible $currentPlanText $true
        Clear-Presets
        $remaining = [Math]::Max(1, [Math]::Round(($script:targetTime - (Get-Date)).TotalMinutes, 2))
        $script:suppressInputEvents = $true
        $unitInput.SelectedIndex = 0
        $amountInput.Text = [string]$remaining
        $script:suppressInputEvents = $false
    } else {
        $backGap.Width = New-Object Windows.GridLength(0)
        $backColumn.Width = New-Object Windows.GridLength(0)
        Visible $currentPlanText $false
        Set-Preset 120 $preset120
    }
    $script:editDirty = $false
    Update-Preview
    if ($editing) { $backButton.Focus() | Out-Null } else { $preset120.Focus() | Out-Null }
}

function Update-ActiveCountdown {
    if (-not $script:targetTime) { return }
    if ($activeStatus.Text -in @('正在执行', '计划已停用')) { return }
    if ($script:targetTime -le (Get-Date)) {
        $countdownText.FontFamily = 'Microsoft YaHei UI'
        $countdownText.FontSize = 22
        $countdownText.Text = '正在执行休眠…'
        Visible $countdownUnitText $false
        if (((Get-Date) - $script:targetTime).TotalSeconds -ge 5) { Refresh-State }
        return
    }
    $countdownText.FontFamily = 'Consolas'
    $countdownText.FontSize = 34
    $left = $script:targetTime - (Get-Date)
    $countdownText.Text = Format-Countdown $left
    $countdownUnitText.Text = if ($left.TotalSeconds -ge 86400) { '天 · 时 : 分 : 秒' } elseif ($left.TotalSeconds -ge 3600) { '时 : 分 : 秒' } else { '分 : 秒' }
    Visible $countdownUnitText $true
    $targetTimeText.Text = (Format-Target $script:targetTime) + ' 进入休眠'
}

function Show-Active($state) {
    $window.MinHeight = 250
    $script:mode = 'Active'
    $script:editingExisting = $false
    $script:targetTime = $state.Target
    $script:activeTaskName = $state.Snapshot.Name
    $isExecuting = ($state.Kind -eq 'Executing')
    $isDisabled = ($state.Kind -eq 'Disabled')
    Visible $unavailableView $false
    Visible $editorView $false
    Visible $activeView $true
    Visible $historyView $false
    Visible $conditionsExpander $true
    Visible $activeAvailabilityPanel $false
    $headerHint.Text = '计划已交给 Windows，可以关闭此窗口'
    if ($isExecuting) {
        $activeDot.Fill = [Windows.Media.BrushConverter]::new().ConvertFromString('#2563EB')
        $activeStatus.Text = '正在执行'
        $activeStatus.Foreground = [Windows.Media.BrushConverter]::new().ConvertFromString('#1D4ED8')
        $countdownText.FontFamily = 'Microsoft YaHei UI'
        $countdownText.FontSize = 22
        $countdownText.Text = '正在执行休眠…'
        Visible $countdownUnitText $false
        $targetTimeText.Text = '此时取消可能已经来不及'
        $modifyButton.IsEnabled = $false
    } elseif ($isDisabled) {
        $activeDot.Fill = [Windows.Media.BrushConverter]::new().ConvertFromString('#D97706')
        $activeStatus.Text = '计划已停用'
        $activeStatus.Foreground = [Windows.Media.BrushConverter]::new().ConvertFromString('#B45309')
        $countdownText.FontFamily = 'Microsoft YaHei UI'
        $countdownText.FontSize = 22
        $countdownText.Text = 'Windows 已停用计划'
        Visible $countdownUnitText $false
        $targetTimeText.Text = if ($script:targetTime) { '原定：' + (Format-Target $script:targetTime) } else { '原定时间无法读取' }
        $modifyButton.IsEnabled = $true
    } else {
        $activeDot.Fill = [Windows.Media.BrushConverter]::new().ConvertFromString('#16A34A')
        $activeStatus.Text = '计划已生效'
        $activeStatus.Foreground = [Windows.Media.BrushConverter]::new().ConvertFromString('#15803D')
        $modifyButton.IsEnabled = $true
        Update-ActiveCountdown
    }
    $window.Dispatcher.BeginInvoke([Action]{ $activeStatus.Focus() | Out-Null }, [Windows.Threading.DispatcherPriority]::Background) | Out-Null
}

function Show-History($state) {
    $window.MinHeight = 250
    $script:mode = 'History'
    $script:activeTaskName = $state.Snapshot.Name
    Visible $unavailableView $false
    Visible $editorView $false
    Visible $activeView $false
    Visible $historyView $true
    Visible $conditionsExpander $true
    $headerHint.Text = '可以清除记录或设置新计划'
    switch ($state.Kind) {
        'Completed' {
            $historyStatus.Text = '命令已运行'
            $historyStatus.Foreground = [Windows.Media.BrushConverter]::new().ConvertFromString('#15803D')
            $historyCard.Background = [Windows.Media.BrushConverter]::new().ConvertFromString('#F0FDF4')
            $historyCard.BorderBrush = [Windows.Media.BrushConverter]::new().ConvertFromString('#BBF7D0')
            $historyTitle.Text = 'Windows 已运行休眠命令'
            $historyBody.Text = '运行时间：' + ('{0:MM月dd日 HH:mm}' -f $state.LastRun)
        }
        'Failed' {
            $historyStatus.Text = '未能执行'
            $historyStatus.Foreground = [Windows.Media.BrushConverter]::new().ConvertFromString('#B42318')
            $historyCard.Background = [Windows.Media.BrushConverter]::new().ConvertFromString('#FEF3F2')
            $historyCard.BorderBrush = [Windows.Media.BrushConverter]::new().ConvertFromString('#FECDCA')
            $historyTitle.Text = '上次休眠没有成功'
            $historyBody.Text = '请确认休眠功能可用后重新设置。'
        }
        'Missed' {
            $historyStatus.Text = '计划已错过'
            $historyStatus.Foreground = [Windows.Media.BrushConverter]::new().ConvertFromString('#B45309')
            $historyCard.Background = [Windows.Media.BrushConverter]::new().ConvertFromString('#FFFBEB')
            $historyCard.BorderBrush = [Windows.Media.BrushConverter]::new().ConvertFromString('#FDE68A')
            $historyTitle.Text = '上次计划没有按时执行'
            $historyBody.Text = '关机、注销或未能从睡眠唤醒都可能导致错过。'
        }
        'Disabled' {
            $historyStatus.Text = '计划已停用'
            $historyStatus.Foreground = [Windows.Media.BrushConverter]::new().ConvertFromString('#B45309')
            $historyCard.Background = [Windows.Media.BrushConverter]::new().ConvertFromString('#FFFBEB')
            $historyCard.BorderBrush = [Windows.Media.BrushConverter]::new().ConvertFromString('#FDE68A')
            $historyTitle.Text = 'Windows 已停用这个计划'
            $historyBody.Text = '重新设置即可恢复。'
        }
        'Executing' {
            $historyStatus.Text = '正在执行'
            $historyStatus.Foreground = [Windows.Media.BrushConverter]::new().ConvertFromString('#1D4ED8')
            $historyCard.Background = [Windows.Media.BrushConverter]::new().ConvertFromString('#EFF6FF')
            $historyCard.BorderBrush = [Windows.Media.BrushConverter]::new().ConvertFromString('#BFDBFE')
            $historyTitle.Text = 'Windows 正在执行休眠'
            $historyBody.Text = '此时取消可能已经来不及，请等待系统响应。'
        }
        default {
            $historyStatus.Text = '计划已结束'
            $historyStatus.Foreground = [Windows.Media.BrushConverter]::new().ConvertFromString('#667085')
            $historyCard.Background = [Windows.Media.Brushes]::White
            $historyCard.BorderBrush = [Windows.Media.BrushConverter]::new().ConvertFromString('#E4E7EC')
            $historyTitle.Text = '上次计划已结束'
            $historyBody.Text = '可以设置新的休眠时间。'
        }
    }
    $window.Dispatcher.BeginInvoke([Action]{ $historyStatus.Focus() | Out-Null }, [Windows.Threading.DispatcherPriority]::Background) | Out-Null
}

function Refresh-State([bool]$forceAvailability = $false) {
    try { $script:availability = Get-HibernateAvailability $forceAvailability }
    catch { $script:availability = [pscustomobject]@{ Available = $false; CanEnable = $false; Kind = 'Unknown'; Message = '暂时无法检查 Windows 的休眠功能，请稍后重试。' } }

    try { $state = Get-PlanState }
    catch {
        $script:availability = [pscustomobject]@{ Available = $false; CanEnable = $false; Kind = 'PlanError'; Message = '暂时无法读取休眠计划，请稍后重试。' }
        Show-Unavailable
        return
    }
    $script:lastPlanState = $state

    if ($state.Kind -in @('Active', 'Executing', 'Disabled')) {
        Show-Active $state
        if (-not $script:availability.Available) {
            Visible $activeAvailabilityPanel $true
            $activeAvailabilityText.Text = '这个计划仍然存在，但休眠功能当前不可用。' + $script:availability.Message + ' 取消计划仍需使用下方“取消计划”。'
            Visible $activeEnableButton ([bool]$script:availability.CanEnable)
        }
        return
    }

    if (-not $script:availability.Available -and $state.Kind -eq 'None') { Show-Unavailable; return }
    if (-not $script:availability.Available) {
        Show-History $state
        $newPlanButton.Content = if ($script:availability.CanEnable) { '启用休眠' } else { '重新检测' }
        $historyBody.Text += ' 当前无法设置新计划：' + $script:availability.Message
        return
    }

    $newPlanButton.Content = '设置新计划'
    switch ($state.Kind) {
        'None' { Show-Editor $false }
        default { Show-History $state }
    }
}

function Register-Plan([double]$minutes) {
    $target = (Get-Date).AddMinutes($minutes)
    $existing = Get-TaskSnapshot $taskName
    if ($existing -and -not (Test-OwnedSnapshot $existing)) { throw 'Task ownership conflict' }
    $folder = Get-SchedulerFolder
    $definition = $script:schedulerService.NewTask(0)
    $definition.RegistrationInfo.Description = $taskDescription
    $definition.Principal.UserId = $identity.Name
    $definition.Principal.LogonType = 3
    $definition.Principal.RunLevel = 0
    $definition.Settings.Enabled = $true
    $definition.Settings.AllowDemandStart = $true
    $definition.Settings.DisallowStartIfOnBatteries = $false
    $definition.Settings.StopIfGoingOnBatteries = $false
    $definition.Settings.WakeToRun = $true
    $definition.Settings.StartWhenAvailable = $false
    $definition.Settings.MultipleInstances = 2
    $definition.Settings.ExecutionTimeLimit = 'PT72H'
    $trigger = $definition.Triggers.Create(1)
    $trigger.StartBoundary = $target.ToString('yyyy-MM-ddTHH:mm:ss')
    $trigger.Enabled = $true
    $action = $definition.Actions.Create(0)
    $action.Path = Join-Path $env:SystemRoot 'System32\shutdown.exe'
    $action.Arguments = '/h'
    $registered = $folder.RegisterTaskDefinition($taskName, $definition, 6, $null, $null, 3, $null)
    $verify = $null
    try { $verify = Convert-RegisteredTask $taskName $registered } catch { }
    if (-not $verify -or $verify.Info.NextRunTime.Year -le 2000 -or [Math]::Abs(($verify.Info.NextRunTime - $target).TotalSeconds) -gt 90) {
        try { $verify = Get-OwnedSnapshot $taskName } catch { }
    }
    if (-not $verify -or $verify.Info.NextRunTime.Year -le 2000 -or [Math]::Abs(($verify.Info.NextRunTime - $target).TotalSeconds) -gt 90) {
        return [pscustomobject]@{ Target = $target; Status = 'Uncertain'; LegacyCleanupFailed = $false }
    }
    $legacy = Get-OwnedLegacySnapshot
    $legacyCleanupFailed = $false
    if ($legacy -and $legacy.Name -ne $taskName) {
        try { $folder.DeleteTask($legacy.Name, 0) }
        catch { if ($_.Exception.HResult -ne -2147024894) { $legacyCleanupFailed = $true } }
    }
    if ($legacyCleanupFailed) {
        # Never knowingly leave two future hibernation tasks. Prefer retaining
        # the visible legacy plan and roll back the newly registered one.
        try { $folder.DeleteTask($taskName, 0) }
        catch { return [pscustomobject]@{ Target = $verify.Info.NextRunTime; Status = 'DuplicateRisk'; LegacyCleanupFailed = $true } }
        return [pscustomobject]@{ Target = $verify.Info.NextRunTime; Status = 'RolledBack'; LegacyCleanupFailed = $true }
    }
    return [pscustomobject]@{ Target = $verify.Info.NextRunTime; Status = 'Verified'; LegacyCleanupFailed = $legacyCleanupFailed }
}

function Remove-OwnedPlan {
    $names = @()
    $current = Get-TaskSnapshot $taskName
    if ($current) {
        if (-not (Test-OwnedSnapshot $current)) { throw 'Task ownership conflict' }
        $names += $taskName
    }
    $legacy = Get-OwnedLegacySnapshot
    if ($legacy) { $names += $legacy.Name }
    $folder = Get-SchedulerFolder
    $removed = 0
    $failed = @()
    foreach ($name in ($names | Select-Object -Unique)) {
        try { $folder.DeleteTask($name, 0); $removed++ }
        catch { if ($_.Exception.HResult -ne -2147024894) { $failed += $name } }
    }
    return [pscustomobject]@{ Removed = $removed; Failed = $failed }
}

$preset30.Add_Checked({ Set-Preset 30 $preset30 })
$preset60.Add_Checked({ Set-Preset 60 $preset60 })
$preset120.Add_Checked({ Set-Preset 120 $preset120 })
$preset240.Add_Checked({ Set-Preset 240 $preset240 })
$amountInput.Add_TextChanged({ if (-not $script:suppressInputEvents) { $script:editDirty = $true; Clear-Presets; Update-Preview } })
$unitInput.Add_SelectionChanged({ if (-not $script:suppressInputEvents) { $script:editDirty = $true; Clear-Presets; Update-Preview } })
$amountInput.Add_PreviewTextInput({
    if ($_.Text -notmatch '^[0-9\.,]+$') { $_.Handled = $true }
})
$amountInput.AddHandler([Windows.DataObject]::PastingEvent, [Windows.DataObjectPastingEventHandler]{
    param($sender, $eventArgs)
    if (-not $eventArgs.DataObject.GetDataPresent([Windows.DataFormats]::Text)) { $eventArgs.CancelCommand(); return }
    $text = [string]$eventArgs.DataObject.GetData([Windows.DataFormats]::Text)
    if ($text -notmatch '^[0-9\.,]+$') { $eventArgs.CancelCommand() }
})

$saveButton.Add_Click({
    if ($script:isBusy) { return }
    $originalSaveText = [string]$saveButton.Content
    $registration = $null
    $wasEdit = $script:editingExisting
    try {
        $minutes = Try-GetMinutes $true
        if ($null -eq $minutes) { return }
        $script:availability = Get-HibernateAvailability $true
        if (-not $script:availability.Available) {
            Show-Toast 'Windows 休眠当前不可用，请先重新检测或启用休眠。' 'Error'
            Refresh-State
            return
        }
        $script:isBusy = $true
        $saveButton.Content = '正在保存…'
        $saveButton.IsEnabled = $false
        $window.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::Render)
        $registration = Register-Plan $minutes
    } catch {
        Show-FriendlyError '设置' $_.Exception
    }
    finally {
        $script:isBusy = $false
        $saveButton.Content = $originalSaveText
        Update-Preview
    }
    if ($registration) {
        Refresh-State
        if ($registration.Status -eq 'Uncertain') {
            Show-Toast ('计划已提交给 Windows，但暂时无法确认状态。请重新打开程序核对：' + (Format-Target $registration.Target)) 'Error'
        } elseif ($registration.Status -eq 'RolledBack') {
            Show-Toast '旧版计划未能清理，因此没有保留新计划，避免出现两次休眠。原计划仍然有效。' 'Error'
        } elseif ($registration.Status -eq 'DuplicateRisk') {
            Show-Toast 'Windows 未能完成旧计划清理，请立即重新打开程序核对计划，避免重复休眠。' 'Error'
        } else {
            $successText = if ($wasEdit) { '计划已更新：' + (Format-Target $registration.Target) } else { '计划已生效：' + (Format-Target $registration.Target) }
            Show-Toast $successText
        }
    }
})

$modifyButton.Add_Click({ Show-Editor $true })
$backButton.Add_Click({ Refresh-State })
$newPlanButton.Add_Click({
    if ($script:availability -and -not $script:availability.Available) {
        if ($script:availability.CanEnable) { Invoke-EnableHibernate } else { Refresh-State $true }
    } else { Show-Editor $false }
})

$cancelPlanButton.Add_Click({
    if ($script:isBusy) { return }
    $when = if ($script:targetTime) { Format-Target $script:targetTime } else { '设定时间' }
    $confirmationText = ('电脑将不会在 {0} 自动休眠。' -f $when) + [Environment]::NewLine + [Environment]::NewLine + '选择“是”取消，选择“否”保留计划。'
    $answer = [Windows.MessageBox]::Show($confirmationText, '取消休眠计划？', [Windows.MessageBoxButton]::YesNo, [Windows.MessageBoxImage]::Question, [Windows.MessageBoxResult]::No)
    if ($answer -eq [Windows.MessageBoxResult]::Yes) {
        try {
            $script:isBusy = $true
            $cancelPlanButton.Content = '正在取消…'
            $cancelPlanButton.IsEnabled = $false
            $modifyButton.IsEnabled = $false
            $window.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::Render)
            $before = Get-PlanState
            if ($before.Kind -eq 'Executing') {
                Show-Toast 'Windows 已开始执行休眠，现在取消可能来不及。' 'Error'
                return
            }
            $removeResult = Remove-OwnedPlan
            Refresh-State
            if ($removeResult.Failed.Count -gt 0) { Show-Toast '主计划状态已刷新，但有旧记录未能清理，请重新打开后再试。' 'Error' }
            elseif ($removeResult.Removed -gt 0) { Show-Toast '休眠计划已取消。' }
            else { Show-Toast '计划已经不存在，无需再次取消。' }
        } catch { Show-FriendlyError '取消' $_.Exception }
        finally {
            $script:isBusy = $false
            $cancelPlanButton.Content = '取消计划'
            $cancelPlanButton.IsEnabled = $true
            $modifyButton.IsEnabled = $true
        }
    }
})

$clearRecordButton.Add_Click({
    if ($script:isBusy) { return }
    try {
        $script:isBusy = $true
        $clearRecordButton.IsEnabled = $false
        $state = Get-PlanState
        if ($state.Kind -in @('Active', 'Executing', 'Disabled')) { throw 'Active plan cannot be cleared as history' }
        $removeResult = Remove-OwnedPlan
        Refresh-State
        if ($removeResult.Failed.Count -gt 0) { Show-Toast '部分旧记录未能清理，请稍后重试。' 'Error' }
        elseif ($removeResult.Removed -gt 0) { Show-Toast '记录已清除。' }
        else { Show-Toast '记录已经不存在。' }
    } catch { Show-FriendlyError '清除' $_.Exception }
    finally { $script:isBusy = $false; $clearRecordButton.IsEnabled = $true }
})

$recheckButton.Add_Click({ Refresh-State $true })
$activeRecheckButton.Add_Click({ Refresh-State $true })
$conditionsToggle.Add_Click({
    $willShow = ($conditionsPanel.Visibility -ne [Windows.Visibility]::Visible)
    Visible $conditionsPanel $willShow
    $conditionsToggle.Content = if ($willShow) { 'ⓘ  收起使用限制' } else { 'ⓘ  使用限制' }
    [Windows.Automation.AutomationProperties]::SetName($conditionsToggle, $(if ($willShow) { '使用限制，已展开' } else { '使用限制，已折叠' }))
})
$enableHibernateButton.Add_Click({ Invoke-EnableHibernate })
$activeEnableButton.Add_Click({ Invoke-EnableHibernate })

$window.Add_PreviewKeyDown({
    if ($_.Key -eq [Windows.Input.Key]::Escape) {
        if ($script:mode -eq 'Edit') { Refresh-State } else { $window.Close() }
        $_.Handled = $true
    } elseif ($_.Key -eq [Windows.Input.Key]::Enter -and ($script:mode -eq 'New' -or ($script:mode -eq 'Edit' -and $script:editDirty)) -and ($_.OriginalSource -eq $amountInput -or $_.OriginalSource -is [Windows.Controls.TextBox])) {
        $saveButton.RaiseEvent((New-Object Windows.RoutedEventArgs([Windows.Controls.Button]::ClickEvent)))
        $_.Handled = $true
    }
})

$timer = New-Object Windows.Threading.DispatcherTimer
$timer.Interval = [timespan]::FromSeconds(1)
$timer.Add_Tick({
    if ($script:mode -eq 'Active') { Update-ActiveCountdown }
})

$window.Add_ContentRendered({
    try {
        $source = [Windows.PresentationSource]::FromVisual($window)
        $dpiScaleY = if ($source -and $source.CompositionTarget) { $source.CompositionTarget.TransformToDevice.M22 } else { 1.0 }
        $workAreaLogicalHeight = [Windows.SystemParameters]::WorkArea.Height / $dpiScaleY
        $window.MaxHeight = [Math]::Max(360, [Math]::Min(760, $workAreaLogicalHeight - 24))
    } catch { }
    Refresh-State
    $timer.Start()
    $window.Activate() | Out-Null
})
$window.Add_Closed({
    $timer.Stop()
    if ($script:enablePollTimer) { $script:enablePollTimer.Stop() }
    if ($script:enableProcess) { $script:enableProcess.Dispose() }
    Reset-SchedulerConnection
    if ($created) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
})

[void]$window.ShowDialog()

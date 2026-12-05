using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Meifeng.Core.Sync;
using MeifengWubi.Ui;

namespace MeifengWubi.Settings;

// 账户页：只负责登录。同步和扩展词库在用户词页
internal static class AccountPage
{
    public static FrameworkElement Build() =>
        UiKit.Page("账户", "登录门户同步账号。", new AccountForm());
}

internal sealed class AccountForm : StackPanel
{
    private readonly TextBox _base = UiKit.Field(placeholder: WubiCloudConfig.DefaultBaseUrl, width: 320);
    private readonly TextBox _email = UiKit.Field(placeholder: "邮箱", width: 320);
    private readonly PasswordBox _password = new() { Width = 320, FontSize = 13 };
    private readonly TextBlock _account = UiKit.Label("", 13, wrap: true);
    private readonly Button _login = new() { Content = "登录", Padding = new Thickness(14, 4, 14, 5), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Button _logout = new() { Content = "退出登录", Padding = new Thickness(14, 4, 14, 5), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _status = UiKit.Label("", 12, secondary: true, wrap: true);
    private readonly TextBlock _registerInfo = UiKit.Label(RegistrationApplyCopy.Hint, 12, secondary: true, wrap: true);
    private readonly Button _registerApply = new() { Content = "在浏览器中申请注册", Padding = new Thickness(14, 4, 14, 5), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly StackPanel _loginForm;
    private readonly FrameworkElement _registerSection;
    // 账号数据区：删除线上同步数据 / 注销账号
    private readonly TextBlock _accountDataInfo = UiKit.Label(
        "删除线上同步数据：清空云端备份的个人词库，同步次数归零；本机词库和账号资料不受影响。\n" +
        "注销账号：永久删除账号及全部线上数据（个人词库备份、本人提交的词条、邀请码、邮箱验证记录、本人提交的注册申请），无法登录也无法恢复；本机词库仍保留在本地。\n" +
        "两项操作都需要输入完整账号邮箱后才能执行。",
        12, secondary: true, wrap: true);
    private readonly Button _clearSync = new() { Content = "删除线上同步数据", Padding = new Thickness(14, 4, 14, 5), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Button _destroyAccount = new() { Content = "注销账号", Padding = new Thickness(14, 4, 14, 5), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly FrameworkElement _accountDataSection;
    private readonly CheckBox _longLived;
    private readonly FrameworkElement _devicesSection;
    private readonly StackPanel _devicesList = new();
    private readonly TextBlock _devicesHint = UiKit.Label("", 12, secondary: true, wrap: true);
    private bool _busy;
    private bool _suppressLongLived;
    private int _sessionsGen;

    public AccountForm()
    {
        _login.SetResourceReference(StyleProperty, "AccentButtonStyle");
        _login.Click += (_, _) => Login();
        _logout.Click += (_, _) => Logout();
        _password.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter) Login();
        };
        _registerApply.Click += (_, _) => OpenRegisterApply();
        _clearSync.Click += (_, _) => ClearSyncData();
        _destroyAccount.Click += (_, _) => DestroyAccount();
        _longLived = UiKit.Check(
            "长期保持登录",
            WubiCloudConfig.LongLivedLogin,
            v =>
            {
                if (_suppressLongLived) return;
                WubiCloudConfig.LongLivedLogin = v;
            });
        var longLivedHint = UiKit.Label("开启后直到修改密码前保持登录；关闭后登录凭证会过期。", 12, secondary: true, wrap: true);
        longLivedHint.MaxWidth = 460;
        _loginForm = UiKit.VStack(8,
            Labeled("请求地址", _base),
            Labeled("邮箱", _email),
            Labeled("密码", _password),
            _longLived,
            longLivedHint,
            _login);
        _account.MaxWidth = _status.MaxWidth = _registerInfo.MaxWidth = _accountDataInfo.MaxWidth = _devicesHint.MaxWidth = 640;
        _account.HorizontalAlignment = _status.HorizontalAlignment = _registerInfo.HorizontalAlignment = _accountDataInfo.HorizontalAlignment = _devicesHint.HorizontalAlignment = HorizontalAlignment.Left;
        var devicesIntro = UiKit.Label("这些设备正在使用当前账号，可远程退出。", 12, secondary: true, wrap: true);
        devicesIntro.MaxWidth = 640;
        devicesIntro.HorizontalAlignment = HorizontalAlignment.Left;
        _devicesSection = UiKit.Card("登录设备", null, UiKit.VStack(8, devicesIntro, _devicesList, _devicesHint));
        _registerSection = UiKit.Card("申请注册", null, UiKit.VStack(8, _registerInfo, _registerApply));
        _accountDataSection = UiKit.Card("账号数据", null, UiKit.VStack(8, _accountDataInfo, UiKit.HStack(8, _clearSync, _destroyAccount)));
        var loginCard = UiKit.Card("登录", null, UiKit.VStack(8, _account, _loginForm, _logout, _status));
        UiKit.AddSpaced(this, 12,
        [
            loginCard,
            _devicesSection,
            _registerSection,
            _accountDataSection
        ]);
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) return;
            Refresh();
            if (WubiCloudConfig.IsLoggedIn) LoadSessions();
        };
        Refresh();
        if (WubiCloudConfig.IsLoggedIn) LoadSessions();
    }

    private static StackPanel Labeled(string title, Control field)
    {
        var caption = UiKit.Label(title, 12);
        caption.Width = 64;
        return UiKit.HStack(8, caption, field);
    }

    private void Refresh()
    {
        var loggedIn = WubiCloudConfig.IsLoggedIn;
        UiKit.Set(_base, WubiCloudConfig.BaseUrl);
        if (_email.Text.Length == 0) UiKit.Set(_email, WubiCloudConfig.UserInfo?.Email ?? "");
        if (WubiCloudConfig.UserInfo is { IsLoggedIn: true } user)
        {
            _account.Text = $"已登录：{(user.Nickname.Length == 0 ? user.Email : user.Nickname)}";
        }
        else
        {
            _account.Text = "未登录。与码表助手、iOS、macOS 共用 portal 账号。";
        }
        _loginForm.Visibility = loggedIn ? Visibility.Collapsed : Visibility.Visible;
        _logout.Visibility = loggedIn ? Visibility.Visible : Visibility.Collapsed;
        // 已登录不再展示申请注册
        _registerSection.Visibility = loggedIn ? Visibility.Collapsed : Visibility.Visible;
        // 登录设备与账号数据只在已登录时展示
        _devicesSection.Visibility = loggedIn ? Visibility.Visible : Visibility.Collapsed;
        _accountDataSection.Visibility = loggedIn ? Visibility.Visible : Visibility.Collapsed;
        _suppressLongLived = true;
        _longLived.IsChecked = WubiCloudConfig.LongLivedLogin;
        _suppressLongLived = false;
        _login.IsEnabled = !_busy;
    }

    private async void Login()
    {
        var mail = _email.Text.Trim();
        var password = _password.Password;
        if (mail.Length == 0 || password.Length == 0)
        {
            UiKit.SetTone(_status, "请填写邮箱和密码", Tone.Error);
            return;
        }
        if (_busy) return;
        _busy = true;
        UiKit.SetTone(_status, "登录中…", Tone.Idle);
        Refresh();
        try
        {
            var info = await WubiCloudApi.LoginAsync(mail, password, _base.Text, _longLived.IsChecked == true);
            _password.Password = "";
            UiKit.SetTone(_status, $"登录成功：{(info.Nickname.Length == 0 ? info.Email : info.Nickname)}", Tone.Idle);
            if (UserDictAutoSync.IsEnabled) UserDictAutoSync.SyncSoon();
        }
        catch (Exception e)
        {
            UiKit.SetTone(_status, e.Message, Tone.Error);
        }
        _busy = false;
        Refresh();
        if (WubiCloudConfig.IsLoggedIn) LoadSessions();
    }

    private void Logout()
    {
        WubiCloudConfig.Logout();
        _password.Password = "";
        _sessionsGen++;
        _devicesList.Children.Clear();
        _devicesHint.Text = "";
        UiKit.SetTone(_status, "已退出登录", Tone.Idle);
        Refresh();
    }

    private async void LoadSessions()
    {
        if (!WubiCloudConfig.IsLoggedIn)
        {
            _sessionsGen++;
            _devicesList.Children.Clear();
            _devicesHint.Text = "";
            return;
        }
        var gen = ++_sessionsGen;
        UiKit.SetTone(_devicesHint, "正在获取登录设备…", Tone.Idle);
        try
        {
            var list = await WubiCloudApi.ListSessionsAsync();
            if (gen != _sessionsGen || !WubiCloudConfig.IsLoggedIn) return;
            RenderDevices(list);
        }
        catch (Exception e)
        {
            if (gen != _sessionsGen) return;
            _devicesList.Children.Clear();
            UiKit.SetTone(_devicesHint, e.Message, Tone.Error);
        }
    }

    private void RenderDevices(IReadOnlyList<WubiCloudApi.DeviceSession> list)
    {
        _devicesList.Children.Clear();
        if (list.Count == 0)
        {
            UiKit.SetTone(_devicesHint, "暂无登录设备", Tone.Idle);
            return;
        }
        UiKit.SetTone(_devicesHint, "", Tone.Idle);
        // 两列 Grid：按行排布，避免 UniformGrid 把整表压成等高格子后看起来挤在一起。
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < list.Count; i++)
        {
            var row = i / 2;
            while (grid.RowDefinitions.Count <= row)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var card = SessionCard(list[i]);
            card.VerticalAlignment = VerticalAlignment.Top;
            card.Margin = new Thickness(0, 0, 0, 10);
            Grid.SetRow(card, row);
            Grid.SetColumn(card, (i % 2) == 0 ? 0 : 2);
            grid.Children.Add(card);
        }
        _devicesList.Children.Add(grid);
    }

    private Border SessionCard(WubiCloudApi.DeviceSession session)
    {
        var client = ClientLabel(session.Client);
        var name = CompactDeviceName(session.DeviceName);
        if (name.Length == 0) name = client.Length > 0 ? client : "未知设备";

        var title = UiKit.Label(name, 13, FontWeights.SemiBold);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.VerticalAlignment = VerticalAlignment.Center;
        title.TextWrapping = TextWrapping.NoWrap;
        var badges = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0)
        };
        if (session.Current) badges.Children.Add(SessionChip("本机", accent: true));
        if (session.LongLived) badges.Children.Add(SessionChip("长期", accent: false));
        var head = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(badges, Dock.Right);
        head.Children.Add(badges);
        head.Children.Add(title);

        var body = new List<UIElement> { head };
        var platformBits = new List<string>();
        if (client.Length > 0 && client != name) platformBits.Add(client);
        if (session.Ip.Length > 0) platformBits.Add(session.Ip);
        if (platformBits.Count > 0)
            body.Add(MetaLine(string.Join(" · ", platformBits)));

        var created = FormatSessionTime(session.CreatedAt);
        if (created.Length > 0)
            body.Add(TimeRow("登录", created, FormatSessionRelative(session.CreatedAt)));
        var used = FormatSessionTime(session.LastUsedAt);
        if (used.Length > 0)
            body.Add(TimeRow("最近使用", used, FormatSessionRelative(session.LastUsedAt)));
        if (!session.LongLived)
        {
            var exp = FormatSessionTime(session.ExpiresAt);
            body.Add(exp.Length > 0 ? TimeRow("到期", exp, "") : MetaLine("会过期"));
        }

        var captured = session;
        var revoke = UiKit.Button(session.Current ? "退出本机" : "退出此设备", () => RevokeSession(captured), small: true);
        revoke.HorizontalAlignment = HorizontalAlignment.Left;
        revoke.Margin = new Thickness(0, 4, 0, 0);
        body.Add(revoke);

        var stack = UiKit.VStack(6, body.ToArray());
        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10),
            Child = stack,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        return card;
    }

    private static TextBlock MetaLine(string text)
    {
        var label = UiKit.Label(text, 11, secondary: true);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        return label;
    }

    // 标签固定宽、绝对时间等宽数字对齐；相对时间用更浅的颜色跟在后面。
    private static Grid TimeRow(string label, string absolute, string relative)
    {
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var key = UiKit.Label(label, 11, secondary: true);
        key.VerticalAlignment = VerticalAlignment.Center;
        var value = UiKit.Label(absolute, 11, secondary: true);
        value.FontFamily = new FontFamily("Cascadia Mono, Consolas, Segoe UI");
        value.Margin = new Thickness(8, 0, 0, 0);
        value.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(key, 0);
        Grid.SetColumn(value, 1);
        grid.Children.Add(key);
        grid.Children.Add(value);
        if (relative.Length > 0)
        {
            var ago = UiKit.Label(relative, 11);
            ago.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
            ago.Margin = new Thickness(8, 0, 0, 0);
            ago.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(ago, 2);
            grid.Children.Add(ago);
        }
        return grid;
    }

    private static string CompactDeviceName(string raw)
    {
        var name = (raw ?? "").Trim();
        if (name.Length == 0) return "";
        var lower = name.ToLowerInvariant();
        if (lower.Contains("mozilla/") || lower.Contains("applewebkit"))
        {
            if (lower.Contains("edg/")) return "Edge 浏览器";
            if (lower.Contains("chrome/")) return "Chrome 浏览器";
            if (lower.Contains("firefox/")) return "Firefox 浏览器";
            if (lower.Contains("safari/") && !lower.Contains("chrome/")) return "Safari 浏览器";
            return "网页浏览器";
        }
        if (name.Length > 36)
            return $"{name[..18]}…{name[^12..]}";
        return name;
    }

    private static string FormatSessionTime(string raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Length >= 19 && text[4] == '-' && text[10] == ' ')
            return text[..16];
        return text;
    }

    private static string FormatSessionRelative(string raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return "";
        if (!TryParseSessionTime(text, out var at)) return text;
        var sec = Math.Max(0, (DateTime.Now - at).TotalSeconds);
        if (sec < 60) return "刚刚";
        if (sec < 3600) return $"{(int)(sec / 60)} 分钟前";
        if (sec < 86_400) return $"{(int)(sec / 3600)} 小时前";
        return $"{(int)(sec / 86_400)} 天前";
    }

    private static bool TryParseSessionTime(string text, out DateTime at)
    {
        if (DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out at))
            return true;
        if (DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out at))
            return true;
        return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out at);
    }

    private async void RevokeSession(WubiCloudApi.DeviceSession session)
    {
        if (_busy) return;
        var client = ClientLabel(session.Client);
        var name = CompactDeviceName(session.DeviceName);
        if (name.Length == 0) name = client.Length > 0 ? client : "未知设备";
        var confirm = session.Current ? "退出本机" : "退出该设备";
        if (!UiKit.Confirm(Window.GetWindow(this), confirm, $"确定退出「{name}」？该设备需要重新登录。", confirm, destructive: true)) return;
        _busy = true;
        UiKit.SetTone(_status, "正在退出该设备…", Tone.Idle);
        Refresh();
        try
        {
            var message = await WubiCloudApi.RevokeSessionAsync(session.Id);
            if (session.Current)
            {
                WubiCloudConfig.Logout();
                _password.Password = "";
                _sessionsGen++;
                _devicesList.Children.Clear();
            }
            UiKit.SetTone(_status, message, Tone.Success);
        }
        catch (Exception e)
        {
            UiKit.SetTone(_status, e.Message, Tone.Error);
        }
        _busy = false;
        Refresh();
        if (WubiCloudConfig.IsLoggedIn) LoadSessions();
    }

    private static string ClientLabel(string client) => client switch
    {
        "wubi86-android" => "Android 输入法",
        "wubi86-windows" => "Windows 输入法",
        "wubi86-macos" => "macOS 输入法",
        "wubi86-ios" => "iOS 输入法",
        "wubi-dict-editor" => "码表助手",
        "ios-wubi-manager" => "注册管理",
        "diary-vue" => "日记网页",
        "diary-ios" => "日记 iOS",
        _ => client
    };

    private static Border SessionChip(string text, bool accent)
    {
        Brush fg;
        Brush bg;
        if (accent)
        {
            fg = (Brush)(Application.Current?.TryFindResource("AccentTextFillColorPrimaryBrush")
                ?? new SolidColorBrush(Color.FromRgb(0x00, 0x78, 0xD4)));
            bg = new SolidColorBrush(Color.FromArgb(0x24, 0x00, 0x78, 0xD4));
            if (Application.Current?.TryFindResource("AccentFillColorDefaultBrush") is SolidColorBrush accentBrush)
            {
                var c = accentBrush.Color;
                bg = new SolidColorBrush(Color.FromArgb(0x28, c.R, c.G, c.B));
                fg = accentBrush;
            }
        }
        else
        {
            fg = new SolidColorBrush(Color.FromRgb(0x8E, 0x8E, 0x93));
            bg = new SolidColorBrush(Color.FromArgb(0x1F, 0x8E, 0x8E, 0x93));
        }
        return new Border
        {
            CornerRadius = new CornerRadius(4),
            Background = bg,
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(0, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = fg,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }

    // 删除线上同步数据：只清空云端个人词库，账号保持登录；需输入完整账号邮箱确认
    private async void ClearSyncData()
    {
        if (_busy) return;
        var mail = ConfirmByEmail("删除线上同步数据",
            "云端备份的个人词库会被删除，同步次数归零。本机词库和账号资料不受影响，下次自动同步时会重新上传本机词库。",
            "删除");
        if (mail == null) return;
        _busy = true;
        UiKit.SetTone(_status, "正在删除线上同步数据…", Tone.Idle);
        Refresh();
        try
        {
            var message = await WubiCloudApi.ClearSyncDataAsync();
            UiKit.SetTone(_status, message, Tone.Success);
        }
        catch (Exception e)
        {
            UiKit.SetTone(_status, e.Message, Tone.Error);
        }
        _busy = false;
        Refresh();
    }

    // 注销账号：先输入完整邮箱，再在服务端删除全部用户数据并清本地登录态
    private async void DestroyAccount()
    {
        if (_busy) return;
        if (ConfirmByEmail("注销账号",
                "注销会永久删除账号资料、云端个人词库、本人提交的词条、邀请码、邮箱验证记录和本人提交的注册申请。注销后无法登录，也无法恢复；本机词库仍保留在本地。",
                "永久注销") == null) return;
        _busy = true;
        UiKit.SetTone(_status, "正在注销…", Tone.Idle);
        Refresh();
        try
        {
            var message = await WubiCloudApi.DestroyAccountAsync();
            WubiCloudConfig.Logout();
            _password.Password = "";
            UiKit.SetTone(_status, message, Tone.Idle);
        }
        catch (Exception e)
        {
            UiKit.SetTone(_status, e.Message, Tone.Error);
        }
        _busy = false;
        Refresh();
    }

    // 破坏性操作确认：要求完整输入当前账号邮箱，一致才返回输入的邮箱，否则返回 null
    private string? ConfirmByEmail(string title, string message, string confirmTitle)
    {
        var expected = (WubiCloudConfig.UserInfo?.Email ?? "").Trim();
        if (expected.Length == 0)
        {
            UiKit.SetTone(_status, "没有读到账号邮箱，请重新登录后再试", Tone.Error);
            return null;
        }
        var typed = UiKit.Prompt(Window.GetWindow(this), title,
            message + $"\n\n请输入账号邮箱 {expected} 以确认。", "", "输入账号邮箱", confirmTitle, destructive: true);
        if (typed == null) return null;
        typed = typed.Trim();
        if (!string.Equals(typed, expected, StringComparison.OrdinalIgnoreCase))
        {
            UiKit.SetTone(_status, "邮箱不一致，操作已取消", Tone.Error);
            return null;
        }
        return typed;
    }

    private void OpenRegisterApply()
    {
        try
        {
            Process.Start(new ProcessStartInfo(WubiCloudConfig.RegisterApplyUrl) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            UiKit.SetTone(_status, e.Message, Tone.Error);
        }
    }
}

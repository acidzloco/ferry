using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Ferry.App.ViewModels;
using Ferry.App.Views.Dialogs;
using Ferry.Core.Transfer;
using Ferry.Screen.Host;
using FluentAvalonia.UI.Controls;

namespace Ferry.App.Services;

/// <summary>Real dialogs (Fluent ContentDialog). One dialog at a time.</summary>
public sealed class DialogService(Func<TopLevel?> topLevel, TimeProvider? time = null) : IDialogService
{
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>A dialog is on screen or waiting to be shown.</summary>
    public bool IsOpen => _one.CurrentCount == 0;

    private async Task<FAContentDialogResult> ShowAsync(FAContentDialog dialog, CancellationToken ct = default)
    {
        try
        {
            await _one.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return FAContentDialogResult.None; // the question stopped mattering while it waited in line: never shown
        }
        try
        {
            if (topLevel() is not { } top) return FAContentDialogResult.None;
            // Still waiting behind another dialog when the question stopped mattering: don't show a stale one.
            if (ct.IsCancellationRequested) return FAContentDialogResult.None;
            return await dialog.ShowAsync(top);
        }
        finally { _one.Release(); }
    }

    private static TextBlock Text(string text, double opacity = 1, IBrush? brush = null) =>
        new() { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = opacity, Foreground = brush, MaxWidth = 440 };

    public async Task<bool> ConfirmAsync(string title, string message) =>
        await ShowAsync(new FAContentDialog
        {
            Title = title, Content = Text(message), PrimaryButtonText = "Yes", CloseButtonText = "Cancel",
            DefaultButton = FAContentDialogButton.Close,
        }) == FAContentDialogResult.Primary;

    public async Task<bool> TrustAsync(string host, string fingerprint, bool changed)
    {
        var panel = new StackPanel { Spacing = 10 };
        if (changed)
        {
            panel.Children.Add(Text($"The identity of {host} is DIFFERENT from last time.", brush: Brushes.OrangeRed));
            panel.Children.Add(Text("This can mean someone is intercepting the connection. Only trust it if you just reinstalled or changed that server.", 0.85));
        }
        else
        {
            panel.Children.Add(Text($"First time connecting to {host}. Check that this fingerprint matches the one shown on the server, then trust it. Ferry will remember it."));
        }
        panel.Children.Add(new SelectableTextBlock { Text = fingerprint, FontFamily = new FontFamily("Consolas,monospace"), FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 440 });
        return await ShowAsync(new FAContentDialog
        {
            Title = changed ? "Server identity changed!" : "Trust this server?",
            Content = panel, PrimaryButtonText = "Trust", CloseButtonText = "Cancel",
            DefaultButton = changed ? FAContentDialogButton.Close : FAContentDialogButton.Primary,
        }) == FAContentDialogResult.Primary;
    }

    public async Task<(ConflictAction Action, bool ForAll)?> AskConflictAsync(string name, string direction)
    {
        var where = direction == "upload" ? "on the server" : "on this PC";
        var overwrite = new RadioButton { Content = "Replace it", IsChecked = true, GroupName = "c" };
        var skip = new RadioButton { Content = "Skip this file", GroupName = "c" };
        var rename = new RadioButton { Content = "Keep both (save with a new name)", GroupName = "c" };
        var all = new CheckBox { Content = "Do this for all remaining files" };
        var panel = new StackPanel { Spacing = 8, Children = { Text($"\"{name}\" already exists {where}."), overwrite, skip, rename, all } };
        var result = await ShowAsync(new FAContentDialog
        {
            Title = "File already exists", Content = panel, PrimaryButtonText = "OK", CloseButtonText = "Decide later",
            DefaultButton = FAContentDialogButton.Primary,
        });
        if (result != FAContentDialogResult.Primary) return null;
        var action = skip.IsChecked == true ? ConflictAction.Skip : rename.IsChecked == true ? ConflictAction.Rename : ConflictAction.Overwrite;
        return (action, all.IsChecked == true);
    }

    public async Task<string?> PromptAsync(string title, string initial)
    {
        var box = new TextBox { Text = initial, MinWidth = 320 };
        box.AttachedToVisualTree += (_, _) => { box.Focus(); box.SelectAll(); };
        return await ShowAsync(new FAContentDialog
        {
            Title = title, Content = box, PrimaryButtonText = "OK", CloseButtonText = "Cancel", DefaultButton = FAContentDialogButton.Primary,
        }) == FAContentDialogResult.Primary ? box.Text : null;
    }

    public async Task<Ferry.Screen.Viewer.ScreenCredentials?> AskScreenCredentialsAsync(string host, string? user, string? password)
    {
        var useCode = new RadioButton { Content = "Share code from the host", GroupName = "screen-signin", IsChecked = string.IsNullOrEmpty(user) };
        var useLogin = new RadioButton { Content = "Ferry user on the host", GroupName = "screen-signin", IsChecked = !string.IsNullOrEmpty(user) };
        var code = new TextBox { PlaceholderText = "6 digits", MaxLength = 6, Width = 140, HorizontalAlignment = HorizontalAlignment.Left };
        var name = new TextBox { Text = user ?? "", PlaceholderText = "User" };
        var pass = new TextBox { Text = password ?? "", PasswordChar = '•', PlaceholderText = "Password" };
        void Sync()
        {
            code.IsEnabled = useCode.IsChecked == true;
            name.IsEnabled = pass.IsEnabled = useLogin.IsChecked == true;
        }
        useCode.IsCheckedChanged += (_, _) => Sync();
        useLogin.IsCheckedChanged += (_, _) => Sync();
        Sync();
        var panel = new StackPanel
        {
            Spacing = 8, MinWidth = 360,
            Children =
            {
                Text($"{host} doesn't know this device yet. The host still has to allow you after this."),
                useCode, code, useLogin, name, pass,
            },
        };
        if (await ShowAsync(new FAContentDialog
            {
                Title = "Sign in to view the screen", Content = panel, PrimaryButtonText = "Connect", CloseButtonText = "Cancel",
                DefaultButton = FAContentDialogButton.Primary,
            }) != FAContentDialogResult.Primary) return null;
        return useCode.IsChecked == true
            ? new Ferry.Screen.Viewer.ScreenCredentials(null, null, code.Text?.Trim())
            : new Ferry.Screen.Viewer.ScreenCredentials(name.Text?.Trim(), pass.Text, null);
    }

    public Task ShowErrorAsync(string title, string message) =>
        ShowAsync(new FAContentDialog { Title = title, Content = Text(message), CloseButtonText = "OK" });

    public async Task<UserEdit?> EditUserAsync(UserEdit? existing)
    {
        var name = new TextBox { Text = existing?.Name ?? "", PlaceholderText = "e.g. ali" };
        var password = new TextBox { PasswordChar = '•', PlaceholderText = existing == null ? "Password" : "Enter the password again" };
        var folder = new TextBox { Text = existing?.Folder ?? "", PlaceholderText = @"Folder to share, e.g. D:\Games" };
        var browse = new Button { Content = "Browse…" };
        browse.Click += async (_, _) => { if (await PickFolderAsync("Folder to share") is { } f) folder.Text = f; };
        var readOnly = new CheckBox { Content = "Read-only (can download, cannot upload or delete)", IsChecked = existing?.ReadOnly ?? false };
        var folderRow = new DockPanel { Children = { browse, folder } };
        DockPanel.SetDock(browse, Dock.Right);
        browse.Margin = new Avalonia.Thickness(6, 0, 0, 0);
        var panel = new StackPanel
        {
            Spacing = 8, Width = 420,
            Children = { Text("Name"), name, Text("Password"), password, Text("Shared folder"), folderRow, readOnly },
        };
        var result = await ShowAsync(new FAContentDialog
        {
            Title = existing == null ? "Add user" : "Edit user", Content = panel, PrimaryButtonText = "Save", CloseButtonText = "Cancel",
            DefaultButton = FAContentDialogButton.Primary,
        });
        return result == FAContentDialogResult.Primary
            ? new UserEdit(name.Text?.Trim() ?? "", password.Text ?? "", folder.Text?.Trim() ?? "", readOnly.IsChecked == true)
            : null;
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        if (topLevel() is not { } top) return null;
        var picked = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return picked.FirstOrDefault()?.TryGetLocalPath();
    }

    public Task<Stream?> PickPictureAsync(string title) => PickPictureAsync(topLevel(), title);

    /// <summary>The system's file picker, on the PC and the phone.</summary>
    public static async Task<Stream?> PickPictureAsync(Avalonia.Controls.TopLevel? top, string title)
    {
        if (top == null) return null;
        var picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Pictures")
            {
                Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp"], MimeTypes = ["image/png", "image/jpeg", "image/webp"],
            }],
        });
        return picked.FirstOrDefault() is { } file ? await file.OpenReadAsync() : null;
    }

    public async Task<Approval> ApproveScreenAsync(ScreenApprovalRequest request, CancellationToken ct)
    {
        var prompt = new ApprovalPromptViewModel(request);
        var dialog = new FAContentDialog
        {
            Title = "Someone wants to view your screen",
            Content = new ApproveScreenDialog { DataContext = prompt },
            PrimaryButtonText = "Allow once",
            SecondaryButtonText = "Always allow this device",
            CloseButtonText = "Deny",
            DefaultButton = FAContentDialogButton.Close, // Enter or Esc never lets anyone in
        };
        var timedOut = false;
        void GiveUp()
        {
            timedOut = true;
            dialog.Hide();
        }
        prompt.Expired += GiveUp;
        var timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (_, _) => prompt.Tick());
        using var cancelled = ct.Register(() => Dispatcher.UIThread.Post(GiveUp));
        timer.Start();
        try { return ToApproval(await ShowAsync(dialog, ct), timedOut || ct.IsCancellationRequested); }
        finally { timer.Stop(); }
    }

    /// <summary>Allow once / Always allow / anything else (Deny, closed, timed out) = Deny.</summary>
    internal static Approval ToApproval(FAContentDialogResult result, bool timedOut) => timedOut ? Approval.Deny : result switch
    {
        FAContentDialogResult.Primary => Approval.AllowOnce,
        FAContentDialogResult.Secondary => Approval.AlwaysAllow,
        _ => Approval.Deny,
    };

    public Task<Ferry.Core.Ai.AiDecision> ApproveAiClientAsync(Ferry.Core.Ai.AiClientIdentity client, CancellationToken ct)
    {
        var vm = new AiApprovalViewModel(client, null, _time);
        return AskAiAsync(vm, new ApproveAiClientDialog { DataContext = vm }, null, ct);
    }

    public Task<Ferry.Core.Ai.AiDecision> ApproveAiWriteAsync(Ferry.Core.Ai.AiWriteRequest request, CancellationToken ct)
    {
        var vm = new AiApprovalViewModel(request.Client, request, _time);
        return AskAiAsync(vm, new ApproveAiWriteDialog { DataContext = vm }, "Deny & disconnect", ct); // = deny and end this AI's session (the full text doesn't fit the button)
    }

    /// <summary>
    /// One AI question. Deny is the default button (Enter and Esc deny); Allow has no focus and stays disabled for
    /// 1.5 s; the 60 s countdown — and the 1.5 s — start when the dialog opens, not while it waits behind another.
    /// </summary>
    private async Task<Ferry.Core.Ai.AiDecision> AskAiAsync(AiApprovalViewModel vm, Control view, string? secondary, CancellationToken ct)
    {
        var dialog = new FAContentDialog
        {
            Title = vm.Title, Content = view, PrimaryButtonText = "Allow", CloseButtonText = "Deny",
            DefaultButton = FAContentDialogButton.Close, IsPrimaryButtonEnabled = false,
        };
        if (secondary != null) dialog.SecondaryButtonText = secondary;
        var open = false;
        var timedOut = false;
        ITimer? clock = null;
        void Close()
        {
            if (open) dialog.Hide();
        }
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.CanAllow)) dialog.IsPrimaryButtonEnabled = vm.CanAllow;
        };
        vm.Expired += () =>
        {
            timedOut = true;
            Close();
        };
        dialog.Opened += (_, _) =>
        {
            open = true;
            if (ct.IsCancellationRequested) { Close(); return; }
            vm.Shown();
            clock = _time.CreateTimer(_ => Dispatcher.UIThread.Post(vm.Update), null, TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(250));
        };
        dialog.Closed += (_, _) => open = false;
        using var cancelled = ct.Register(() => Dispatcher.UIThread.Post(Close));
        FAContentDialogResult result;
        try
        {
            result = await ShowAsync(dialog, ct);
        }
        finally
        {
            clock?.Dispose();
        }
        if (timedOut) return Ferry.Core.Ai.AiDecision.TimedOut;
        if (ct.IsCancellationRequested) return Ferry.Core.Ai.AiDecision.Deny;
        return result switch
        {
            FAContentDialogResult.Primary when vm.CanAllow => Ferry.Core.Ai.AiDecision.Allow,
            FAContentDialogResult.Secondary => Ferry.Core.Ai.AiDecision.DenyAndDisconnect,
            _ => Ferry.Core.Ai.AiDecision.Deny,
        };
    }

    public async Task<bool> EditSiteAsync(SiteEditorViewModel editor)
    {
        var dialog = new FAContentDialog
        {
            Title = string.IsNullOrEmpty(editor.Name) ? "New site" : editor.Name,
            Content = new SiteEditorView { DataContext = editor },
            PrimaryButtonText = "Save", CloseButtonText = "Cancel", DefaultButton = FAContentDialogButton.Primary,
            IsPrimaryButtonEnabled = editor.IsValid,
        };
        editor.PropertyChanged += (_, _) => dialog.IsPrimaryButtonEnabled = editor.IsValid;
        return await ShowAsync(dialog) == FAContentDialogResult.Primary;
    }
}

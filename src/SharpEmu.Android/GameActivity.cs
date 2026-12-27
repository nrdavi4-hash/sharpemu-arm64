
// Copyright (C) 2026 SharpEmu Emulator Project
// SPDX-License-Identifier: GPL-2.0-or-later

using Android.Content.PM;
using Android.Graphics;
using AndroidX.Core.View;
using AndroidX.Lifecycle;
using AndroidX.SavedState;
using Org.Libsdl.App;
using Org.Sharpemu.Android.Overlay;

namespace SharpEmu.Android;

/// <summary>
/// Android gameplay Activity for SharpEmu.
/// SDL3 owns the native Android window.
/// SharpEmu managed runtime executes on SDLActivity's SDL thread.
/// Compose provides the gameplay overlay.
/// </summary>
[Activity(
    Name = "org.sharpemu.android.GameActivity",
    Process = ":game",
    AlwaysRetainTaskState = true,
    ConfigurationChanges =
        ConfigChanges.LayoutDirection |
        ConfigChanges.Locale |
        ConfigChanges.FontScale |
        ConfigChanges.Orientation |
        ConfigChanges.UiMode |
        ConfigChanges.ScreenLayout |
        ConfigChanges.ScreenSize |
        ConfigChanges.SmallestScreenSize |
        ConfigChanges.Keyboard |
        ConfigChanges.KeyboardHidden |
        ConfigChanges.Navigation,
    Exported = true,
    LaunchMode = global::Android.Content.PM.LaunchMode.SingleTop,
    ScreenOrientation =
        global::Android.Content.PM.ScreenOrientation.SensorLandscape,
    SupportsPictureInPicture = true)]
public sealed class GameActivity :
    SDLActivity,
    ILifecycleOwner,
    IViewModelStoreOwner,
    ISavedStateRegistryOwner
{
    private const string LogTag = "SharpEmu";

    private const string ExtraGamePath =
        "org.sharpemu.android.extra.GAME_PATH";

    private const string ExtraGameId =
        "org.sharpemu.android.extra.GAME_ID";

    private const string ExtraAppRoot =
        "org.sharpemu.android.extra.APP_ROOT";

    private const string ExtraRenderDiagnostics =
        "org.sharpemu.android.extra.RENDER_DIAG_CAPTURE_ENABLED";

    private readonly LifecycleRegistry _lifecycleRegistry;

    private readonly SavedStateRegistryController
        _savedStateRegistryController;

    private readonly ViewModelStore _viewModelStore = new();

    private bool _overlayAttached;
    private bool _destroyed;

    public GameActivity()
    {
        _lifecycleRegistry = new LifecycleRegistry(this);

        _savedStateRegistryController =
            SavedStateRegistryController.Create(this);
    }

    public Lifecycle Lifecycle => _lifecycleRegistry;

    public ViewModelStore ViewModelStore => _viewModelStore;

    public SavedStateRegistry SavedStateRegistry =>
        _savedStateRegistryController.SavedStateRegistry;

    // SDL3 native library required by SDLActivity.
    protected override string[] GetLibraries()
    {
        return ["SDL3"];
    }

    // =========================================================
    // SDL THREAD - GAME EXECUTION
    // =========================================================

    protected override void Main()
    {
        global::Android.Util.Log.Info(
            LogTag,
            "[GAME] SDL thread started.");

        string gamePath =
            Intent?.GetStringExtra(ExtraGamePath) ?? string.Empty;

        string titleId =
            Intent?.GetStringExtra(ExtraGameId) ?? string.Empty;

        string appRoot =
            Intent?.GetStringExtra(ExtraAppRoot) ?? string.Empty;

        if (string.IsNullOrWhiteSpace(gamePath))
        {
            LogError("No game path received from launch Intent.");
            return;
        }

        if (!System.IO.File.Exists(gamePath))
        {
            LogError($"Game executable does not exist: {gamePath}");
            return;
        }

        try
        {
            gamePath = System.IO.Path.GetFullPath(gamePath);
        }
        catch (Exception exception)
        {
            LogError($"Invalid game path: {exception}");
            return;
        }

        global::Android.Util.Log.Info(
            LogTag,
            $"[GAME] Executable: {gamePath}");

        global::Android.Util.Log.Info(
            LogTag,
            $"[GAME] Title ID: {titleId}");

        global::Android.Util.Log.Info(
            LogTag,
            $"[GAME] Application root: {appRoot}");

        try
        {
            global::Android.Util.Log.Info(
                LogTag,
                "[GAME] Initializing SharpEmu runtime.");

            GameSession.RunOnCurrentThread(
                gamePath,
                titleId,
                appRoot);

            global::Android.Util.Log.Info(
                LogTag,
                "[GAME] SharpEmu runtime returned.");
        }
        catch (Exception exception)
        {
            LogError(
                $"Game execution failed: {exception}");
        }
    }

    // =========================================================
    // ACTIVITY CREATION
    // =========================================================

    protected override void OnCreate(
        global::Android.OS.Bundle? savedInstanceState)
    {
        RequestedOrientation =
            global::Android.Content.PM.ScreenOrientation.SensorLandscape;

        _savedStateRegistryController.PerformRestore(
            savedInstanceState);

        base.OnCreate(savedInstanceState);

        RequestedOrientation =
            global::Android.Content.PM.ScreenOrientation.SensorLandscape;

        _lifecycleRegistry.HandleLifecycleEvent(
            Lifecycle.Event.OnCreate);

        if (Window is null)
        {
            LogError("Android Window is unavailable.");
            return;
        }

        var decorView = Window.DecorView;

        ViewTreeLifecycleOwner.Set(decorView, this);

        ViewTreeViewModelStoreOwner.Set(decorView, this);

        ViewTreeSavedStateRegistryOwner.Set(decorView, this);

        ApplyImmersiveFullscreen();

        AttachGameplayOverlay();
    }

    // =========================================================
    // COMPOSE OVERLAY
    // =========================================================

    private void AttachGameplayOverlay()
    {
        if (_overlayAttached || _destroyed)
            return;

        try
        {
            bool renderDiagCaptureEnabled =
                Intent?.GetBooleanExtra(
                    ExtraRenderDiagnostics,
                    false) ?? false;

            GameOverlayHost.Instance.Attach(
                this,
                renderDiagCaptureEnabled);

            _overlayAttached = true;

            global::Android.Util.Log.Info(
                LogTag,
                "[OVERLAY] Gameplay overlay attached.");
        }
        catch (Exception exception)
        {
            LogError(
                $"Could not attach gameplay overlay: {exception}");
        }
    }

    // =========================================================
    // LANDSCAPE ORIENTATION
    // =========================================================

    public override void SetOrientationBis(
        int w,
        int h,
        bool resizable,
        string? hint)
    {
        RequestedOrientation =
            global::Android.Content.PM.ScreenOrientation.SensorLandscape;
    }

    // =========================================================
    // WINDOW FOCUS
    // =========================================================

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);

        if (hasFocus && !_destroyed)
        {
            ApplyImmersiveFullscreen();
        }
    }

    // =========================================================
    // FULLSCREEN
    // =========================================================

    private void ApplyImmersiveFullscreen()
    {
        if (Window is null || _destroyed)
            return;

        try
        {
            Window.SetStatusBarColor(Color.Transparent);

            Window.SetNavigationBarColor(Color.Transparent);

            WindowCompat.SetDecorFitsSystemWindows(
                Window,
                false);

            var controller =
                new WindowInsetsControllerCompat(
                    Window,
                    Window.DecorView);

            controller.SystemBarsBehavior =
                WindowInsetsControllerCompat
                    .BehaviorShowTransientBarsBySwipe;

            controller.Hide(
                WindowInsetsCompat.Type.SystemBars());
        }
        catch (Exception exception)
        {
            LogError(
                $"Fullscreen configuration failed: {exception}");
        }
    }

    // =========================================================
    // ACTIVITY LIFECYCLE
    // =========================================================

    protected override void OnStart()
    {
        base.OnStart();

        _lifecycleRegistry.HandleLifecycleEvent(
            Lifecycle.Event.OnStart);
    }

    protected override void OnResume()
    {
        base.OnResume();

        if (_destroyed)
            return;

        RequestedOrientation =
            global::Android.Content.PM.ScreenOrientation.SensorLandscape;

        _lifecycleRegistry.HandleLifecycleEvent(
            Lifecycle.Event.OnResume);

        ApplyImmersiveFullscreen();
    }

    protected override void OnPause()
    {
        _lifecycleRegistry.HandleLifecycleEvent(
            Lifecycle.Event.OnPause);

        base.OnPause();
    }

    protected override void OnStop()
    {
        _lifecycleRegistry.HandleLifecycleEvent(
            Lifecycle.Event.OnStop);

        base.OnStop();
    }

    // =========================================================
    // ACTIVITY DESTRUCTION
    // =========================================================

    protected override void OnDestroy()
    {
        _destroyed = true;

        global::Android.Util.Log.Info(
            LogTag,
            "[GAME] Activity destruction requested.");

        GameSession.Stop();

        _lifecycleRegistry.HandleLifecycleEvent(
            Lifecycle.Event.OnDestroy);

        _viewModelStore.Clear();

        base.OnDestroy();
    }

    // =========================================================
    // LOGGING
    // =========================================================

    private static void LogError(string message)
    {
        global::Android.Util.Log.Error(
            LogTag,
            "[ERROR] " + message);
    }
}


// Copyright (C) 2026 SharpEmu Emulator Project
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.IO;
using SharpEmu.Core.Cpu;
using SharpEmu.Core.Runtime;
using SharpEmu.HLE;
using SharpEmu.Libs.VideoOut;
using SharpEmu.Logging;

namespace SharpEmu.Android;

internal static class GameSession
{
    private static readonly SharpEmuLogger Log =
        SharpEmuLog.For("SharpEmu.Android");

    private static readonly object SessionLock = new();

    private static ISharpEmuRuntime? _runtime;
    private static bool _isRunning;

    public static bool IsRunning
    {
        get
        {
            lock (SessionLock)
                return _isRunning;
        }
    }

    public static void RunOnCurrentThread(
        string gamePath,
        string titleId,
        string appRoot)
    {
        lock (SessionLock)
        {
            if (_isRunning)
            {
                Log.Warn("[SESSION] Another game is already running.");
                return;
            }

            _isRunning = true;
        }

        try
        {
            RunGame(gamePath, titleId, appRoot);
        }
        catch (Exception ex)
        {
            Log.Error("[SESSION] Unexpected execution failure.", ex);
        }
        finally
        {
            lock (SessionLock)
            {
                _runtime = null;
                _isRunning = false;
            }

            Log.Info("[SESSION] Session finished.");
        }
    }

    private static void RunGame(
        string gamePath,
        string titleId,
        string appRoot)
    {
        SharpEmuLog.MinimumLevel = LogLevel.Debug;

        Log.Info(BuildInfo.Banner);
        Log.Info("[SESSION] Preparing Android game session.");

        // Validate executable path.
        if (string.IsNullOrWhiteSpace(gamePath))
        {
            Log.Error("[LOADER] Game path is empty.");
            return;
        }

        if (!File.Exists(gamePath))
        {
            Log.Error($"[LOADER] Executable not found: {gamePath}");
            return;
        }

        try
        {
            gamePath = Path.GetFullPath(gamePath);
        }
        catch (Exception ex)
        {
            Log.Error("[LOADER] Invalid game path.", ex);
            return;
        }

        Log.Info($"[LOADER] Game: {gamePath}");
        Log.Info($"[LOADER] Title ID: {titleId}");
        Log.Info($"[LOADER] App root: {appRoot}");

        // Configure Android video mode.
        HostVideoOptions videoOptions =
            OperatingSystem.IsAndroid()
                ? HostVideoOptions.Default with
                {
                    WindowMode = HostWindowMode.Borderless
                }
                : HostVideoOptions.Default;

        if (!HostVideoHost.TryConfigureVideo(videoOptions))
        {
            Log.Error("[VIDEO] Failed to configure video host.");
            return;
        }

        Log.Info("[VIDEO] Video host configured.");

        // ARM64 Android uses the interpreter.
        var options = new SharpEmuRuntimeOptions
        {
            CpuEngine = CpuExecutionEngine.Interpreter
        };

        ISharpEmuRuntime runtime;

        try
        {
            runtime = SharpEmuRuntime.CreateDefault(options);
        }
        catch (Exception ex)
        {
            Log.Error("[RUNTIME] Runtime initialization failed.", ex);
            return;
        }

        lock (SessionLock)
            _runtime = runtime;

        try
        {
            Log.Info("[LOADER] Starting guest execution.");

            OrbisGen2Result result = runtime.Run(gamePath);

            Log.Info($"[LOADER] Execution result: {result}");

            string diagnostics =
                runtime.LastExecutionDiagnostics ?? string.Empty;

            if (!string.IsNullOrWhiteSpace(diagnostics))
            {
                Log.Warn("[DIAGNOSTICS] " + diagnostics);
            }

            if (result != OrbisGen2Result.ORBIS_GEN2_OK)
            {
                Log.Error(
                    $"[LOADER] Game execution failed: {result}");
            }
            else
            {
                Log.Info("[LOADER] Game execution completed.");
            }
        }
        catch (Exception ex)
        {
            Log.Error("[RUNTIME] Guest execution exception.", ex);
        }
        finally
        {
            runtime.Dispose();

            lock (SessionLock)
            {
                if (ReferenceEquals(_runtime, runtime))
                    _runtime = null;
            }
        }
    }

    public static void Stop()
    {
        // The runtime currently has no documented cooperative
        // cancellation API. Do not dispose it while Run() is active.
        Log.Info(
            "[SESSION] Stop requested. Cooperative cancellation is not implemented.");
    }

    // Virtual gamepad: intentionally inactive until connected
    // to the guest-visible input implementation.
    public static void SetPadButton(int button, bool pressed)
    {
        Log.Debug(
            $"[INPUT] Button={button}, Pressed={pressed}");
    }

    public static void SetPadAxis(int axis, int value)
    {
        Log.Debug(
            $"[INPUT] Axis={axis}, Value={value}");
    }

    public static void RequestRenderDiagCapture()
    {
        Log.Info("[VIDEO] Render diagnostic capture requested.");
    }
}

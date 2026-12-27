// Copyright (C) 2026 SharpEmu Emulator Project
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using SharpEmu.HLE.Host;

namespace SharpEmu.Android;

internal static class GameLibraryStore
{
    private static readonly object Lock = new();

    private static List<GameRecord>? _cache;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    // =========================================================
    // ADICIONAR JOGO EXTRAÍDO
    // =========================================================

    public static bool AddGameFolder(string displayName, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        try
        {
            path = Path.GetFullPath(path);

            if (!Directory.Exists(path))
                return false;

            string? ebootPath = FindEboot(path);

            if (ebootPath is null)
                return false;

            ebootPath = Path.GetFullPath(ebootPath);

            lock (Lock)
            {
                List<GameRecord> games = Load();

                GameRecord? existing = games.FirstOrDefault(
                    game => PathsEqual(game.Path, ebootPath));

                if (existing is not null)
                    return true;

                var metadata = TryReadParamJson(ebootPath, path);

                string title = !string.IsNullOrWhiteSpace(metadata.Title)
                    ? metadata.Title!
                    : !string.IsNullOrWhiteSpace(displayName)
                        ? displayName
                        : Path.GetFileName(path);

                string id = !string.IsNullOrWhiteSpace(metadata.TitleId)
                    ? metadata.TitleId!
                    : ebootPath;

                long sizeBytes = GetFileSize(ebootPath);

                string icon = FindCoverFor(ebootPath, path) ?? string.Empty;

                games.Add(new GameRecord(
                    Id: id,
                    Title: title,
                    Path: ebootPath,
                    Source: path,
                    Icon: icon,
                    Version: metadata.Version ?? string.Empty,
                    SizeBytes: sizeBytes
                ));

                return Save(games);
            }
        }
        catch (Exception exception) when (
            exception is IOException or
            UnauthorizedAccessException or
            ArgumentException or
            NotSupportedException)
        {
            return false;
        }
    }

    // =========================================================
    // LOCALIZAR EBOOT.BIN
    // =========================================================

    private static string? FindEboot(string root)
    {
        string directPath = Path.Combine(root, "eboot.bin");

        if (File.Exists(directPath))
            return directPath;

        try
        {
            return Directory
                .EnumerateFiles(
                    root,
                    "eboot.bin",
                    SearchOption.AllDirectories)
                .FirstOrDefault();
        }
        catch (Exception exception) when (
            exception is IOException or
            UnauthorizedAccessException)
        {
            return null;
        }
    }

    // =========================================================
    // LISTAR JOGOS
    // =========================================================

    public static string GetGames()
    {
        lock (Lock)
        {
            List<GameRecord> games = Load();

            return JsonSerializer.Serialize(
                games.Select(game => new
                {
                    id = game.Id,
                    title = game.Title,
                    path = game.Path,
                    source = game.Source,
                    icon = game.Icon,
                    version = game.Version,
                    sizeBytes = game.SizeBytes
                }),
                JsonOptions);
        }
    }

    // =========================================================
    // REMOVER JOGO DA BIBLIOTECA
    // =========================================================

    public static bool DeleteGame(
        string gameId,
        bool forceDeleteFolder)
    {
        if (string.IsNullOrWhiteSpace(gameId))
            return false;

        lock (Lock)
        {
            List<GameRecord> games = Load();

            GameRecord? match = games.FirstOrDefault(
                game => string.Equals(
                    game.Id,
                    gameId,
                    StringComparison.OrdinalIgnoreCase));

            if (match is null)
                return false;

            games.Remove(match);

            if (!Save(games))
            {
                games.Add(match);
                return false;
            }

            // Por segurança, a remoção normal nunca apaga
            // os arquivos instalados.
            if (forceDeleteFolder)
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(match.Source) &&
                        Directory.Exists(match.Source))
                    {
                        Directory.Delete(
                            match.Source,
                            recursive: true);
                    }
                }
                catch (Exception exception) when (
                    exception is IOException or
                    UnauthorizedAccessException)
                {
                    // O cadastro já foi removido.
                    // Os arquivos permanecem no armazenamento.
                }
            }

            return true;
        }
    }

    // =========================================================
    // CAMINHO DO ARQUIVO DE BIBLIOTECA
    // =========================================================

    private static string StorePath
    {
        get
        {
            string root =
                AndroidHostPaths.InternalFilesRoot ??
                AndroidHostPaths.ExternalFilesRoot ??
                AppContext.BaseDirectory;

            return Path.Combine(root, "games.json");
        }
    }

    // =========================================================
    // CARREGAR BIBLIOTECA
    // =========================================================

    private static List<GameRecord> Load()
    {
        if (_cache is not null)
            return _cache;

        try
        {
            if (File.Exists(StorePath))
            {
                string json = File.ReadAllText(StorePath);

                _cache =
                    JsonSerializer.Deserialize<List<GameRecord>>(json)
                    ?? new List<GameRecord>();

                return _cache;
            }
        }
        catch (Exception exception) when (
            exception is IOException or
            UnauthorizedAccessException or
            JsonException)
        {
            // Se o arquivo estiver inválido,
            // inicia uma biblioteca vazia.
        }

        _cache = new List<GameRecord>();

        return _cache;
    }

    // =========================================================
    // SALVAR BIBLIOTECA
    // =========================================================

    private static bool Save(List<GameRecord> games)
    {
        string temporaryPath = StorePath + ".tmp";

        try
        {
            string? directory = Path.GetDirectoryName(StorePath);

            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            string json = JsonSerializer.Serialize(
                games,
                JsonOptions);

            File.WriteAllText(temporaryPath, json);

            File.Move(
                temporaryPath,
                StorePath,
                overwrite: true);

            _cache = games;

            return true;
        }
        catch (Exception exception) when (
            exception is IOException or
            UnauthorizedAccessException or
            JsonException)
        {
            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch
            {
                // Ignora falha de limpeza.
            }

            return false;
        }
    }

    // =========================================================
    // LER METADADOS DO JOGO
    // =========================================================

    private static (
        string? Title,
        string? TitleId,
        string? Version
    ) TryReadParamJson(string ebootPath, string gameRoot)
    {
        try
        {
            string? executableDirectory =
                Path.GetDirectoryName(ebootPath);

            if (executableDirectory is null)
                return (null, null, null);

            string[] candidates =
            {
                Path.Combine(
                    executableDirectory,
                    "sce_sys",
                    "param.json"),

                Path.Combine(
                    gameRoot,
                    "sce_sys",
                    "param.json")
            };

            string? paramPath = candidates.FirstOrDefault(
                File.Exists);

            if (paramPath is null)
                return (null, null, null);

            using JsonDocument document =
                JsonDocument.Parse(File.ReadAllText(paramPath));

            JsonElement root = document.RootElement;

            string? titleId = ReadString(root, "titleId");

            string? version =
                ReadString(root, "contentVersion") ??
                ReadString(root, "masterVersion");

            string? title = null;

            if (root.TryGetProperty(
                    "localizedParameters",
                    out JsonElement localized) &&
                localized.ValueKind == JsonValueKind.Object)
            {
                string? defaultLanguage =
                    ReadString(localized, "defaultLanguage");

                if (!string.IsNullOrWhiteSpace(defaultLanguage) &&
                    localized.TryGetProperty(
                        defaultLanguage,
                        out JsonElement defaultBlock))
                {
                    title = ReadString(defaultBlock, "titleName");
                }

                if (string.IsNullOrWhiteSpace(title))
                {
                    foreach (JsonProperty property in
                             localized.EnumerateObject())
                    {
                        title = ReadString(
                            property.Value,
                            "titleName");

                        if (!string.IsNullOrWhiteSpace(title))
                            break;
                    }
                }
            }

            return (
                Clean(title),
                Clean(titleId),
                Clean(version)
            );
        }
        catch (Exception exception) when (
            exception is IOException or
            UnauthorizedAccessException or
            JsonException or
            InvalidOperationException)
        {
            return (null, null, null);
        }
    }

    private static string? ReadString(
        JsonElement element,
        string propertyName)
    {
        if (!element.TryGetProperty(
                propertyName,
                out JsonElement value))
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static string? Clean(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim();
    }

    // =========================================================
    // LOCALIZAR CAPA
    // =========================================================

    private static string? FindCoverFor(
        string ebootPath,
        string gameRoot)
    {
        string? executableDirectory =
            Path.GetDirectoryName(ebootPath);

        if (executableDirectory is null)
            return null;

        string[] directories =
        {
            executableDirectory,
            gameRoot
        };

        string[] filenames =
        {
            "icon0.png",
            "pic0.png"
        };

        foreach (string directory in directories)
        {
            string sceSys = Path.Combine(
                directory,
                "sce_sys");

            foreach (string filename in filenames)
            {
                string cover = Path.Combine(
                    sceSys,
                    filename);

                if (File.Exists(cover))
                    return cover;
            }
        }

        return null;
    }

    // =========================================================
    // TAMANHO DO EXECUTÁVEL
    // =========================================================

    private static long GetFileSize(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception exception) when (
            exception is IOException or
            UnauthorizedAccessException)
        {
            return 0;
        }
    }

    // =========================================================
    // COMPARAÇÃO DE CAMINHOS
    // =========================================================

    private static bool PathsEqual(string first, string second)
    {
        try
        {
            return string.Equals(
                Path.GetFullPath(first).TrimEnd(
                    Path.DirectorySeparatorChar),
                Path.GetFullPath(second).TrimEnd(
                    Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    // =========================================================
    // MODELO DA BIBLIOTECA
    // =========================================================

    private sealed record GameRecord(
        string Id,
        string Title,
        string Path,
        string Source,
        string Icon,
        string Version,
        long SizeBytes
    );
}

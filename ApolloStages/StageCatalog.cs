using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Stagehand.Definitions;

namespace ApolloStages;

/// <summary>Where a stage belongs: the same fields Stagehand uses to tell places apart.</summary>
public sealed record StageSpot(string World, ushort Territory, int Ward, int Division, int House, int Room);

/// <summary>One line of stages/stages.json in the repository.</summary>
public sealed record StageEntry(string Id, string Name, string File, StageSpot Location);

public sealed record StageIndex(List<StageEntry> Stages);

/// <summary>A stage from the catalog, ready to hand to Stagehand, or the reason it couldn't be loaded.</summary>
public sealed record LoadedStage(StageEntry Entry, string? Definition, string? Error);

/// <summary>
/// The list of venue stages, downloaded from the repository so new signs and decorations reach everyone without a
/// plugin update. Every file is kept on disk, so the stages still show when GitHub can't be reached, and a file is
/// downloaded again only when it has changed (GitHub's ETag).
/// </summary>
public sealed class StageCatalog : IDisposable
{
    /// <summary>
    /// HEAD is the repository's default branch, so committing a stage file there publishes it. Raw GitHub files
    /// can take a few minutes to update after a push.
    /// </summary>
    public const string BaseUrl = "https://raw.githubusercontent.com/lithkast/ApolloNCC/HEAD/ApolloStages/stages/";

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private readonly string cacheDir;
    private readonly SemaphoreSlim refreshing = new(1, 1);
    private readonly CancellationTokenSource stopping = new();

    private volatile IReadOnlyList<LoadedStage> stages = Array.Empty<LoadedStage>();

    public StageCatalog(string configDirectory)
    {
        this.cacheDir = Path.Combine(configDirectory, "stages");
        Directory.CreateDirectory(this.cacheDir);
        this.http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ApolloStages", "1.0"));
    }

    /// <summary>Raised on a background thread whenever <see cref="Stages"/> changes.</summary>
    public event Action? Changed;

    public IReadOnlyList<LoadedStage> Stages => this.stages;

    public DateTimeOffset? LastChecked { get; private set; }

    /// <summary>Why the last check couldn't reach the repository, if it couldn't. Cached stages still show.</summary>
    public string? LastError { get; private set; }

    public bool IsRefreshing => this.refreshing.CurrentCount == 0;

    /// <summary>Checks the repository again if the last check is older than <paramref name="maxAge"/>.</summary>
    public void RefreshIfOlderThan(TimeSpan maxAge)
    {
        if (this.LastChecked is { } last && DateTimeOffset.UtcNow - last < maxAge)
            return;
        _ = this.RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        if (!await this.refreshing.WaitAsync(0).ConfigureAwait(false))
            return;
        try
        {
            var token = this.stopping.Token;
            string? error = null;

            var indexText = await this.FetchAsync("stages.json", token).ConfigureAwait(false);
            if (indexText.Error != null)
                error = indexText.Error;
            if (indexText.Text == null)
            {
                this.LastError = error ?? "The stage list could not be read.";
                this.LastChecked = DateTimeOffset.UtcNow;
                return;
            }

            StageIndex? index;
            try
            {
                index = JsonSerializer.Deserialize<StageIndex>(indexText.Text, Json);
            }
            catch (JsonException ex)
            {
                this.LastError = $"stages.json is not valid: {ex.Message}";
                this.LastChecked = DateTimeOffset.UtcNow;
                return;
            }

            var loaded = new List<LoadedStage>();
            foreach (var entry in index?.Stages ?? [])
            {
                if (token.IsCancellationRequested)
                    return;
                if (string.IsNullOrWhiteSpace(entry.Id) || string.IsNullOrWhiteSpace(entry.File) || entry.Location == null)
                    continue;

                var file = await this.FetchAsync(entry.File, token).ConfigureAwait(false);
                error ??= file.Error;
                loaded.Add(file.Text == null
                    ? new LoadedStage(entry, null, file.Error ?? "Not downloaded yet.")
                    : Parse(entry, file.Text));
            }

            this.stages = loaded;
            this.LastError = error;
            this.LastChecked = DateTimeOffset.UtcNow;
            this.Changed?.Invoke();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            this.LastError = ex.Message;
            this.LastChecked = DateTimeOffset.UtcNow;
            Plugin.Log.Error(ex, "Refreshing the stage catalog failed");
        }
        finally
        {
            this.refreshing.Release();
        }
    }

    public void Dispose()
    {
        this.stopping.Cancel();
        this.http.Dispose();
    }

    private static LoadedStage Parse(StageEntry entry, string json)
    {
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        return StageDefinition.TryParseJSONStream(stream, out var definition) && definition != null
            ? new LoadedStage(entry, definition.ToDefinitionString(), null)
            : new LoadedStage(entry, null, "The stage file could not be read by Stagehand.");
    }

    /// <summary>
    /// Downloads one file from the repository, or uses the copy on disk when it hasn't changed or GitHub can't be
    /// reached.
    /// </summary>
    private async Task<(string? Text, string? Error)> FetchAsync(string name, CancellationToken token)
    {
        // A file name from stages.json must not climb out of the cache folder.
        var safe = Path.GetFileName(name);
        if (safe != name || safe.Length == 0)
            return (null, $"{name} is not a plain file name.");

        var cached = Path.Combine(this.cacheDir, safe);
        var etagFile = cached + ".etag";
        var haveCopy = File.Exists(cached);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + Uri.EscapeDataString(safe));
            if (haveCopy && File.Exists(etagFile) && EntityTagHeaderValue.TryParse(File.ReadAllText(etagFile), out var etag))
                request.Headers.IfNoneMatch.Add(etag);

            using var response = await this.http.SendAsync(request, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotModified && haveCopy)
                return (await File.ReadAllTextAsync(cached, token).ConfigureAwait(false), null);
            if (!response.IsSuccessStatusCode)
            {
                var why = $"{safe}: GitHub answered {(int)response.StatusCode}.";
                return haveCopy ? (await File.ReadAllTextAsync(cached, token).ConfigureAwait(false), why) : (null, why);
            }

            var text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            await File.WriteAllTextAsync(cached, text, token).ConfigureAwait(false);
            if (response.Headers.ETag is { } newTag)
                await File.WriteAllTextAsync(etagFile, newTag.ToString(), token).ConfigureAwait(false);
            else if (File.Exists(etagFile))
                File.Delete(etagFile);
            return (text, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            if (token.IsCancellationRequested)
                throw new OperationCanceledException(token);
            var why = $"{safe}: {ex.Message}";
            return haveCopy ? (await File.ReadAllTextAsync(cached, CancellationToken.None).ConfigureAwait(false), why) : (null, why);
        }
    }
}

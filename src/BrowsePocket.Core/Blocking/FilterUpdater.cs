using System.Net;
using System.Net.Http.Headers;

namespace BrowsePocket.Blocking;

/// <summary>
/// Fetches EasyList and EasyPrivacy at most once a week, using the ETag so an unchanged list costs
/// one small request (Android design doc 9.4). Lists are written atomically next to their ETag, so a
/// failed download leaves the previous copy in use.
/// </summary>
public sealed class FilterUpdater(HttpClient http, ContentBlocker blocker)
{
    public static readonly TimeSpan Interval = TimeSpan.FromDays(7);

    /// <summary>Updates every enabled list that is missing or older than a week; returns true when any changed.</summary>
    public async Task<bool> UpdateDueAsync(IEnumerable<FilterList> lists, CancellationToken cancel = default)
    {
        var changed = false;
        foreach (var list in lists)
        {
            if (!list.Enabled) continue;
            var file = blocker.FileFor(list);
            var info = new FileInfo(file);
            if (info.Exists && DateTime.UtcNow - info.LastWriteTimeUtc < Interval) continue;
            try
            {
                changed |= await UpdateAsync(list, file, cancel);
            }
            catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException)
            {
                // Offline or the server is down: keep the copy we have and try again next start.
            }
        }
        return changed;
    }

    private async Task<bool> UpdateAsync(FilterList list, string file, CancellationToken cancel)
    {
        var etagFile = file + ".etag";
        using var request = new HttpRequestMessage(HttpMethod.Get, list.Url);
        if (File.Exists(file) && File.Exists(etagFile) && EntityTagHeaderValue.TryParse(await File.ReadAllTextAsync(etagFile, cancel), out var etag))
            request.Headers.IfNoneMatch.Add(etag);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        if (response.StatusCode == HttpStatusCode.NotModified)
        {
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
            return false;
        }
        response.EnsureSuccessStatusCode();
        var temp = file + ".part";
        await using (var target = File.Create(temp))
        {
            await response.Content.CopyToAsync(target, cancel);
        }
        // A list that does not look like Adblock Plus syntax (a captive portal page, say) is not used.
        var first = File.ReadLines(temp).FirstOrDefault() ?? "";
        if (!first.StartsWith("[Adblock", StringComparison.OrdinalIgnoreCase) && !first.StartsWith('!'))
        {
            File.Delete(temp);
            return false;
        }
        File.Move(temp, file, overwrite: true);
        if (response.Headers.ETag is { } newTag) await File.WriteAllTextAsync(etagFile, newTag.ToString(), cancel);
        else File.Delete(etagFile);
        return true;
    }
}

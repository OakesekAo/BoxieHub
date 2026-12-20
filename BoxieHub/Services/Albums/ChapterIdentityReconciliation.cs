using System.Text.Json;
using BoxieHub.Data;
using BoxieHub.Models;
using BoxieHub.Models.BoxieCloud;
using Microsoft.EntityFrameworkCore;

namespace BoxieHub.Services.Albums;

/// <summary>
/// Tonie Cloud can regenerate every chapter ID on PATCH. Only a confirmed,
/// ordered PATCH response can establish old-to-new identities; never infer them
/// from a later GET or repair an uncertain upload by replaying it.
/// Changes participate in the caller's single SaveChanges transaction.
/// </summary>
public static class ChapterIdentityReconciliation
{
    public static async Task ApplyAsync(ApplicationDbContext db, string householdId, string tonieId,
        IReadOnlyList<ChapterDto> requested, CreativeTonieDto response, CancellationToken ct = default)
    {
        var returned = response.Chapters;
        if (response.HouseholdId != householdId || response.Id != tonieId ||
            returned == null || returned.Count != requested.Count ||
            returned.Any(c => string.IsNullOrWhiteSpace(c.Id)) ||
            returned.Select(c => c.Id).Distinct().Count() != returned.Count ||
            requested.Select(c => c.Id).Distinct().Count() != requested.Count ||
            !returned.Select(c => c.Title).SequenceEqual(requested.Select(c => c.Title)) ||
            returned.Where((c, i) => c.Seconds > 0 && requested[i].Seconds > 0 &&
                Math.Abs(c.Seconds - requested[i].Seconds) > 1).Any())
            throw new WorkflowException("The cloud returned an unexpected chapter list. Check the Tonie before making another change.");

        var identities = requested.Select((chapter, i) => (chapter.Id, Returned: returned[i]))
            .ToDictionary(p => p.Id, p => p.Returned);
        var jobs = await db.AlbumUploads.Where(j => j.HouseholdId == householdId && j.TonieId == tonieId &&
            (j.Status == AlbumUploadStatus.Completed || j.Status == AlbumUploadStatus.Transcoding)).ToListAsync(ct);
        foreach (var job in jobs)
        {
            var tracks = job.Tracks;
            if (!tracks.Any(t => identities.ContainsKey(t.ChapterId))) continue;
            job.TracksJson = JsonSerializer.Serialize(tracks.Select(t =>
                identities.TryGetValue(t.ChapterId, out var chapter) ? t with { ChapterId = chapter.Id } : t));
            job.Revision = Guid.NewGuid();
        }
        var usages = await db.MediaLibraryUsages.Where(u => u.HouseholdId == householdId && u.TonieId == tonieId).ToListAsync(ct);
        foreach (var usage in usages)
            if (identities.TryGetValue(usage.ChapterId, out var chapter))
            {
                usage.ChapterId = chapter.Id;
                usage.ChapterTitle = chapter.Title;
            }
    }
}

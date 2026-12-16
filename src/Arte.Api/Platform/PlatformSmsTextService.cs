using Arte.Core.Data;
using Arte.Core.Messaging;
using Arte.Core.Platform;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Platform;

public static class PlatformSmsTextService
{
    public static async Task<string> ResolveAsync(ArteDbContext db, string key, CancellationToken ct)
    {
        var row = await db.PlatformSmsTexts.AsNoTracking().SingleOrDefaultAsync(x => x.Key == key, ct);
        if (row is not null && !string.IsNullOrWhiteSpace(row.Text))
            return row.Text;
        return SmsTemplates.DefaultFor(key);
    }

    public static async Task<PlatformSmsText?> FindAsync(ArteDbContext db, string key, CancellationToken ct) =>
        await db.PlatformSmsTexts.SingleOrDefaultAsync(x => x.Key == key, ct);
}

using Microsoft.EntityFrameworkCore;
using MuhasebeTakip2.App.Data;

namespace MuhasebeTakip2.App.Services;

public sealed class PrivatePresenceTracker(TimeProvider clock)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);
    private readonly PersonState[] people = [new(), new()];

    private sealed record Tab(long Sequence, DateTime EventAt, DateTime ReceivedAt, bool Visible);

    private sealed class PersonState
    {
        public Dictionary<Guid, Tab> Tabs { get; } = new();
        public SemaphoreSlim SaveGate { get; } = new(1);
        public DateTime? LastExit { get; set; }
        public DateTime? SavedExit { get; set; }
        public DateTime? LatestTabEnd { get; set; }
        public bool Online { get; set; }
    }

    public bool Update(int person, Guid tabId, long sequence, bool visible, DateTime eventAt)
    {
        var state = people[person - 1];
        lock (state)
        {
            var now = clock.GetUtcNow().UtcDateTime;
            if (eventAt <= now - Timeout || eventAt > now + Timeout)
                return false;

            Advance(state, now);
            if (state.Tabs.TryGetValue(tabId, out var previous) && sequence <= previous.Sequence)
                return false;

            eventAt = eventAt > now ? now : eventAt;
            state.Tabs[tabId] = new(sequence, eventAt, now, visible);
            if (!visible)
            {
                if (state.Online)
                    RecordTabEnd(state, eventAt);
                else if (eventAt > (state.LastExit ?? DateTime.UnixEpoch))
                    state.LastExit = eventAt;
            }
            Advance(state, now);
            return true;
        }
    }

    public (bool Online, DateTime? LastExit) Read(int person)
    {
        var state = people[person - 1];
        lock (state)
        {
            Advance(state, clock.GetUtcNow().UtcDateTime);
            return (state.Online, state.LastExit);
        }
    }

    private static void RecordTabEnd(PersonState state, DateTime at)
    {
        if (state.LatestTabEnd is null || at > state.LatestTabEnd)
            state.LatestTabEnd = at;
    }

    private static void Advance(PersonState state, DateTime now)
    {
        var online = false;
        foreach (var (id, tab) in state.Tabs)
        {
            if (tab.ReceivedAt + Timeout + Timeout <= now)
                state.Tabs.Remove(id);

            if (!tab.Visible)
                continue;
            if (tab.EventAt + Timeout > now)
                online = true;
            else
                RecordTabEnd(state, tab.EventAt);
        }

        if (state.Online && !online && state.LatestTabEnd > (state.LastExit ?? DateTime.UnixEpoch))
            state.LastExit = state.LatestTabEnd;
        if (!online)
            state.LatestTabEnd = null;
        state.Online = online;
    }

    public async Task SaveExitAsync(int person, AppDbContext db, CancellationToken cancellationToken)
    {
        var state = people[person - 1];
        lock (state)
        {
            if (state.LastExit == state.SavedExit)
                return;
        }

        await state.SaveGate.WaitAsync(cancellationToken);
        try
        {
            DateTime exit;
            lock (state)
            {
                if (state.LastExit is not DateTime pending || pending == state.SavedExit)
                    return;
                exit = pending;
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "PrivatePresence" ("PersonNumber", "LastSeenAtUtc", "ShowLastSeen")
                VALUES ({person}, {exit}, {true})
                ON CONFLICT ("PersonNumber") DO UPDATE SET "LastSeenAtUtc" = EXCLUDED."LastSeenAtUtc"
                WHERE "PrivatePresence"."LastSeenAtUtc" < EXCLUDED."LastSeenAtUtc"
                """, cancellationToken);
            lock (state)
                state.SavedExit = exit;
        }
        finally
        {
            state.SaveGate.Release();
        }
    }
}

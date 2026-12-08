using Microsoft.AspNetCore.Components;

using Novis.Dashboard.Formatting;

namespace Novis.Dashboard.Components;

/// <summary>
/// Base for pages that stay current without a refresh. Once interactive, a page:
/// <list type="bullet">
/// <item>follows the event log and reloads (at most once a second) after a relevant event;</item>
/// <item>reloads every <see cref="FastRefresh"/> while something runs (progress and output aren't events)
/// and every <see cref="SlowRefresh"/> otherwise (heartbeats aren't events either);</item>
/// <item>re-renders every second, so "3 s ago" and elapsed times move.</item>
/// </list>
/// </summary>
public abstract class LivePage : ComponentBase, IAsyncDisposable
{
    internal static readonly TimeSpan Tick = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan FastRefresh = TimeSpan.FromSeconds(2);
    internal static readonly TimeSpan SlowRefresh = TimeSpan.FromSeconds(15);

    private readonly CancellationTokenSource _disposed = new();
    private DateTimeOffset _lastLoad;
    private volatile bool _dirty;
    private bool _started;
    private DashboardFormat? _format;

    [Inject]
    internal DashboardData Data { get; set; } = default!;

    [Inject]
    internal LiveStatus Live { get; set; } = default!;

    [Inject]
    internal TimeProvider Time { get; set; } = default!;

    [Inject]
    internal DashboardSettings Settings { get; set; } = default!;

    /// <summary>Links inside the dashboard, from the <see cref="DashboardView"/> the page is in.</summary>
    [CascadingParameter]
    internal DashboardLinks? CascadedLinks { get; set; }

    internal DashboardLinks Links => CascadedLinks ?? DashboardLinks.Standalone;

    internal IJobDashboardClient Client => Data.Client;

    internal DashboardFormat Format => _format ??= new DashboardFormat(Settings.DisplayTimeZone);

    /// <summary>The time the page was last rendered for.</summary>
    internal DateTimeOffset Now { get; private set; }

    /// <summary>A load failed; shown in a banner while the last good data stays on screen.</summary>
    internal string? LoadError { get; private set; }

    /// <summary>Cancelled when the page goes away.</summary>
    internal CancellationToken PageToken => _disposed.Token;

    /// <summary>Loads the page's data.</summary>
    internal abstract Task LoadAsync(CancellationToken cancellationToken);

    /// <summary>Whether to reload every <see cref="FastRefresh"/>, for example while a run is in progress.</summary>
    internal virtual bool WantsFastRefresh => false;

    /// <summary>Whether an event changes what this page shows.</summary>
    internal virtual bool IsRelevant(JobEvent jobEvent) => true;

    /// <summary>Called on every tick after any reload; for incremental work such as following output.</summary>
    internal virtual Task OnTickAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    protected override async Task OnInitializedAsync()
    {
        Now = Time.GetUtcNow();
        await ReloadAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override void OnAfterRender(bool firstRender)
    {
        // Prerendering renders once and is thrown away; only a live (interactive) page follows events.
        if (!_started && RendererInfo.IsInteractive)
        {
            _started = true;
            _ = FollowEventsAsync(_disposed.Token);
            _ = TickAsync(_disposed.Token);
        }
    }

    /// <summary>Reloads now and re-renders; for after a command.</summary>
    internal async Task RefreshAsync()
    {
        await ReloadAsync().ConfigureAwait(false);
        await InvokeAsync(StateHasChanged).ConfigureAwait(false);
    }

    /// <summary>Stops following events and ticking.</summary>
    public async ValueTask DisposeAsync()
    {
        await _disposed.CancelAsync().ConfigureAwait(false);
        _disposed.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task ReloadAsync()
    {
        try
        {
            _dirty = false;
            _lastLoad = Time.GetUtcNow();
            await LoadAsync(PageToken).ConfigureAwait(false);
            LoadError = null;
        }
        catch (OperationCanceledException) when (PageToken.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // A failed load keeps the last data on screen and is retried.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LoadError = ex.Message;
        }
    }

    private async Task FollowEventsAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                Live.State = LiveState.Live;
                await foreach (JobEvent jobEvent in Client.SubscribeAsync(null, cancellationToken).ConfigureAwait(false))
                {
                    if (IsRelevant(jobEvent))
                    {
                        _dirty = true;
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A dropped subscription is retried; the page keeps polling meanwhile.
            catch (Exception)
#pragma warning restore CA1031
            {
                Live.State = LiveState.Reconnecting;
                _dirty = true; // events may have been missed
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), Time, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task TickAsync(CancellationToken cancellationToken)
    {
        using PeriodicTimer timer = new(Tick, Time);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                Now = Time.GetUtcNow();
                TimeSpan sinceLoad = Now - _lastLoad;
                if (_dirty || sinceLoad >= SlowRefresh || (WantsFastRefresh && sinceLoad >= FastRefresh))
                {
                    await ReloadAsync().ConfigureAwait(false);
                }

                await OnTickAsync(cancellationToken).ConfigureAwait(false);
                await InvokeAsync(StateHasChanged).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }
}

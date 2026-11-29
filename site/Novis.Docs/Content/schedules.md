A recurring job's schedule is a cron expression, read in a time zone. Code sets it, configuration can
override it, and the dashboard can change it while the app runs.

## Cron with seconds

Novis cron expressions have **six** fields. The first is seconds:

```text
┌───────────── second (0–59)
│ ┌─────────── minute (0–59)
│ │ ┌───────── hour (0–23)
│ │ │ ┌─────── day of month (1–31, L for the last day)
│ │ │ │ ┌───── month (1–12 or JAN–DEC)
│ │ │ │ │ ┌─── day of week (0–6 or SUN–SAT, 0 is Sunday)
│ │ │ │ │ │
0 0 6 * * 1-5
```

| Expression | Runs |
| --- | --- |
| `*/30 * * * * *` | Every 30 seconds |
| `0 */5 * * * *` | Every 5 minutes |
| `0 0 * * * *` | At the start of every hour |
| `0 30 2 * * *` | Every day at 02:30 |
| `0 0 6 * * 1-5` | Weekdays at 06:00 |
| `0 0 9 1 * *` | The first of every month at 09:00 |
| `0 0 0 L * *` | Midnight on the last day of every month |

An expression copied from a five-field cron (`*/5 * * * *`) is a build error. The error suggests the
six-field version (`0 */5 * * * *`).

Novis parses cron with [Cronos](https://github.com/HangfireIO/Cronos). Try an expression in the
[cron playground](cron).

## Time zones

A schedule is read in UTC unless the job names an IANA time zone:

```csharp
[RecurringJob("0 0 6 * * 1-5", Name = "send-sales-report", TimeZone = "Europe/Stockholm")]
```

Runs then follow the local clock through daylight saving changes. A time that doesn't exist on the
day the clocks go forward runs when they change. A time that happens twice on the day they go back
runs once.

## Missed occurrences

When no scheduler is running, for example during a deploy, occurrences pass without runs. When a
scheduler reaches an occurrence more than `MisfireThreshold` (one minute by default) late, the job's
`Misfire` policy decides:

- `RunOnce` (the default): run once to catch up, then continue with the next future occurrence.
- `Skip`: skip everything missed and continue with the next future occurrence.

## Overlap

By default a job never runs alongside itself. If an occurrence is due while the previous run is still
going, that occurrence is skipped. Set `Overlap = OverlapPolicy.Allow` to let runs overlap.

## Overriding in configuration

Every attribute setting can be overridden in configuration, under `Novis:Jobs:<job name>`, without a
rebuild:

```json
{
  "Novis": {
    "Jobs": {
      "send-sales-report": {
        "Cron": "0 30 7 * * 1-5",
        "TimeZone": "Europe/London",
        "MaxAttempts": 3
      }
    }
  }
}
```

The keys are the attribute's: `Cron`, `TimeZone`, `Queue`, `Description`, `Overlap`, `Misfire`,
`MaxAttempts` and `TimeoutSeconds`. An invalid value stops the app at startup, and the error names
the configuration key. Configuration can also give a `[Job]` a cron, which makes it recurring.

## Changing a schedule from the dashboard

On a recurring job's page, **Edit schedule** changes its cron or time zone while the app runs. Before
you save, it previews the next occurrences, computed the same way the scheduler will. The change
applies from the next occurrence, and a run in progress isn't affected. The job shows as *edited*
until you reset it to the schedule in code.

The same is available as `IJobManager.SetScheduleAsync` and `ResetScheduleAsync`, and in the
[HTTP API](docs/http-api).

The order of precedence is **dashboard, then configuration, then the attribute**. The dashboard's
change is kept in the store, so a redeploy doesn't undo it.

## Pausing

Pausing a job stops the scheduler from creating runs for it, and you can still run it on demand.
Resuming continues from the next occurrence; occurrences that passed while it was paused don't run.

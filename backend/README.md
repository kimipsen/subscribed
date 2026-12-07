# Subscribed backend (net11.0)

Modular monolith: `Subscribed.Api` (host, BFF, static SPA, admin CLI) → `Subscribed.Subscriptions`
(subscription events, state, calculator, service, endpoints) and `Subscribed.Household`
(aggregate, events, inline view, endpoints, membership) → `Subscribed.Platform` (event store
configuration, error mapping, grants, schema versioning, Data Protection keys, readiness, problems).
Design: [foundation draft](https://github.com/kimipsen/subscribed/blob/agentic/project-foundation/design/docs/agentic/project-foundation/design.md)
(rev. 3, sections 3–8, 10, 12, 14). Its historical review status is preserved on the design branch.

## B-1: event-store evidence and decision

Collected on 2026-11-11 in this worktree with the real toolchain: .NET SDK 11.0.100 (runtime
11.0.0), PostgreSQL 18 (isolated local test cluster), Node 24.22.2. The scratch probe lived in a
temporary directory and was deleted; the experiments are re-asserted permanently by the
persistence suite (AC2, AC19, AC20) against the exact `grants.sql`.

| Step | Result |
| --- | --- |
| E1 | Marten **9.59.0** (latest stable on nuget.org); Npgsql latest **10.0.3**. Marten 9.59.0 resolves Npgsql **9.0.4**. |
| E2 | From `project.assets.json` of a `net11.0` probe: Marten 9.59.0, JasperFx 2.102.0, JasperFx.Events 2.102.0, Weasel.Core/Postgresql/Storage 9.50.0 ship `lib/net9.0` and `lib/net10.0` (highest **net10.0**, selected for net11.0). Npgsql 9.0.4 ships `lib/net6.0`, `lib/net8.0`. |
| E3 | The [official 9.59.0 release notes](https://github.com/JasperFx/marten/releases/tag/V9.59.0) describe the JasperFx/Weasel dependency updates and fixes; they declare neither .NET 11 support nor an incompatibility. This is runtime-tested compatibility, not a declared `net11.0` target. |
| E4 | `dotnet new console -f net11.0` + `Marten 9.59.0` + `dotnet build -warnaserror`: 0 warnings, 0 errors (no NU1701/NU1202/NU1605). The whole solution builds with `-warnaserror`. |
| E5 | See "Grant derivation" below. **No UPDATE, DELETE or TRUNCATE on `mt_events` is needed.** |
| E6 | (a) two sessions at the same expected version and (b) a stale explicit version throw `JasperFx.Events.EventStreamUnexpectedMaxEventIdException` → `JasperFx.ConcurrencyException` → `System.Exception`, with **no** inner `PostgresException`. (c) concurrent `StartStream` of the same id throws `Marten.Exceptions.ExistingStreamIdCollisionException` → `Marten.Exceptions.MartenException` → `System.Exception`, no inner `PostgresException`. A 42501 surfaces either as a raw `Npgsql.PostgresException` or as `Marten.Exceptions.MartenCommandException` with an inner `PostgresException` whose `TableName` is empty (the object name is in `MessageText`). |

**Grant derivation (E5).** Store configured exactly as in production (`SubscribedStore`): schema
`subscribed`, string stream ids, Rich append mode, headers enabled, inline single-stream view
projection, a DP key document. The migrator applied the schema; the app role then ran: start a
stream, append at the expected version, rehydrate + load the view, insert + query DP keys, and
the three E6 conflict cases. Objects created: tables `mt_events`, `mt_streams`,
`mt_event_progression`, `mt_event_projection_floors`, `mt_high_water_skips`,
`mt_doc_deadletterevent`, the document tables (the household and subscription views at the time of the probe; the payment option view of schema version 3 follows the same pattern), and sequence `mt_events_sequence`; 24
functions (`mt_quick_append_events`, `mt_archive_stream`, `mt_mark_event_progression`,
`mt_jsonb_*`, …), **all `SECURITY INVOKER` and owned by the migrator**. Rich mode executes none of
them, so `grants.sql` revokes EXECUTE from PUBLIC and grants none.

* Sufficiency: with exactly the 11 privileges in
  [`grants.sql`](src/Subscribed.Platform/Database/grants.sql) every scenario passed as the app role.
* Necessity: the probe was re-run 11 times, each time omitting one privilege; every run failed with
  42501 in at least one scenario (e.g. without `UPDATE` on `mt_streams` the second append fails;
  without `SELECT` on `mt_events` rehydration fails; without `INSERT` on `mt_doc_dp_key` key storage fails).
* Observation: a failed append makes Marten write *tombstone* events to the `mt_tombstone` stream
  (`INSERT … ON CONFLICT DO NOTHING` into `mt_streams`, INSERT into `mt_events`). INSERT only.
* The same probe passed with Npgsql 10.0.3; the solution pins **9.0.4**, the version Marten 9.59.0 declares.

**Decision.** Marten passes the least-privilege rule (append-only events, exact grants, invoker
functions, one distinguishable conflict type per case). Per the design's decision table this is
the **"Marten compatible, not declared"** outcome (highest TFM `net10.0` resolved for `net11.0`;
no upstream .NET 11 declaration). This implementation selects Marten provisionally based on the
successful experiments, following the request to implement the drafts. Explicit acceptance of the
"compatible, not declared" support status remains a release gate; it is not asserted here.
G0 (AC1–AC5, AC19, AC20 on SDK 11.0.x) passes in `Subscribed.Persistence.Tests`. The custom
Npgsql store of §5.1 was therefore **not** implemented. If the approver rejects the
"not declared" status, the fallback remains §5.1; `EventStoreErrors.Map` is the only
library-aware code to change besides `SubscribedStore`.

Marten-specific consequences: `grants.sql` names Marten's tables (`mt_events`, `mt_streams`,
`mt_events_sequence`, `mt_doc_household_view`, `mt_doc_subscription_view`, `mt_doc_payment_option_view`, `mt_doc_dp_key`) instead of §5.1's
`events/streams/views/dp_keys`; Marten 9 supports only asynchronous data access, so the synchronous
`IXmlRepository` bridges with `Task.Run(...).GetAwaiter().GetResult()` (no synchronization context
in ASP.NET Core; the key ring is cached).

The `mt_doc_subscription_view` grant (`SELECT, INSERT, UPDATE`) mirrors `mt_doc_household_view`: both
are inline single-stream snapshots written through the same append-and-save path, so the privilege set
shown necessary and sufficient for the household view applies unchanged. The subscription tests run
as the same least-privilege role, readiness verifies the new grant, and the app role still has no
`DELETE` on any table (a removed subscription is flagged `removed = true`, never deleted).

Schema version 2 added that document table and grant. Schema version 3 (`SchemaVersion.Current`) adds `mt_doc_payment_option_view`
with the same `SELECT, INSERT, UPDATE` grant, for the payment option view (see "Payment options" below); `admin db migrate`
creates the table, records version 3 and re-applies `grants.sql`, and readiness stays at 503 until it has run.

## Projects

| Project | Contents |
| --- | --- |
| `src/Subscribed.Platform` | `SubscribedStore` (only Marten configuration), `EventStoreErrors.Map` (only library-aware error code), `Database/grants.sql` (embedded, single source), `SchemaMigrator` + `SchemaVersion`, `ReadinessProbe`, `MartenXmlRepository` (DP keys), RFC 9457 `Problem`, `MemberIdentity`, `SecurityLog` |
| `src/Subscribed.Household` | v1 events with explicit aliases, `Household` aggregate (rehydrate/decide), `HouseholdView` + inline projection, `HouseholdService`, rebuild, endpoints, `HouseholdMembership` authorization handler; the household time zone (`TimeZoneIds`, `ITimeZoneSource`) and the calendar feed secret (`CalendarFeedSecrets`); MCP token storage and management (`McpTokenSecrets`, `McpTokenUse`, `McpTokenEndpoints`) |
| `src/Subscribed.Subscriptions` | sixteen `subscription.*.v1` events with explicit aliases, `SubscriptionState` (the Marten document and the domain state in one: a self-aggregating inline snapshot), `SubscriptionDecisions` (commands to events, field and invariant checks), `SubscriptionCalculator` (status, current price, history, period totals, with exact rational arithmetic), `ReportPeriod`, `SubscriptionService`, the migrator-only `SubscriptionProjectionRebuilder`, the known-services catalog (`Catalog/`), DTOs and `/api/subscriptions` endpoints; `PaymentOptions/` holds the three `payment_option.*.v1` events, `PaymentOptionState`, `PaymentOptionDecisions`, `PaymentOptionService`, its rebuilder and the `/api/payment-options` endpoints; `Calendar/` holds the iCal feed builder (`CalendarFeedBuilder`, `IcsWriter`, `VTimeZoneWriter`, `CalendarFeedText`), see "Calendar reminders" |
| `src/Subscribed.Api` | `Program` (web, `--check-config`, `--probe-live`, `admin …`), `SubscribedApp` (composition/pipeline), BFF (`OidcSetup`, `SessionCookie`, `BffEndpoints`, `RequestGuards`), `SpaHost`, health, `AdminCli`, `Calendar/CalendarEndpoints` (the anonymous `/calendar/{secret}/subscribed.ics` feed) and `Mcp/` (the `McpBearer` scheme, the `/mcp` read tools, the tool wrapper, the 64 KB body cap and the content-free `McpLog`), see "MCP server" |
| `tests/Subscribed.UnitTests` | invariants (AC7), golden event fixtures + unknown alias (AC6), validators, error map |
| `tests/Subscribed.Persistence.Tests` | AC1–AC5, AC19, AC20 on PostgreSQL 18 as the least-privilege role |
| `tests/Subscribed.Api.Tests` | HTTP tests on TestServer with the in-process stub IdP (AC8–AC15, AC12b, AC21), child-process startup tests (AC13), admin CLI |
| `tests/Subscribed.TestSupport` | PostgreSQL fixture, stub OpenID Provider, log capture (test-only; no production bypass) |

## Period totals and pause periods

The overview and the detail show what a subscription **costs over a chosen period**: the sum of the charges that fall inside it,
worked out from its price history, its start and end dates and its pause periods. This replaces the old run-rate "per year" figure.

### `/api/subscriptions`

| Endpoint | Success | Notes |
| --- | --- | --- |
| `GET /api/subscriptions?period=` | `200` overview: `asOf`, `period`, `subscriptions`, `totals` | `period` is optional |
| `GET /api/subscriptions/{id}?period=` | `200` detail | same `period` rule |
| `GET /api/subscriptions/periods` | `200` `{ years, currentYear }` | the calendar years the selector offers |
| `POST /api/subscriptions/{id}/pauses` | `200` detail and a new `ETag` | body `{ pauseDate, resumeDate? }`, appends `subscription.pause_period_added.v1` |
| `PUT /api/subscriptions/{id}/pauses/{periodId}` | `200` detail and a new `ETag` | same body, appends `subscription.pause_period_changed.v1` |
| `DELETE /api/subscriptions/{id}/pauses/{periodId}` | `200` detail and a new `ETag` | appends `subscription.pause_period_removed.v1` |
| `POST /api/subscriptions/{id}/pause` | `200` detail and a new `ETag` | the button: opens a period starting today |
| `POST /api/subscriptions/{id}/resume` | `200` detail and a new `ETag` | the button: closes today's open period |

- **The `period` parameter.** `year-YYYY` (1900 to 9999, exactly four digits), `last-12-months` or `next-12-months`. Absent means
  the current calendar year (UTC today). A calendar year runs Jan 1 to Dec 31. *Last 12 months* is `today - 12 months + 1 day`
  through today and *next 12 months* is today through `today + 12 months - 1 day`, both inclusive, so every period is exactly 12
  months and the average per month is `total / 12`. A value that cannot be parsed, or a repeated parameter, is `400` with a
  `period` field error on `GET`. After a **mutation** the same mistake is not an error: the write has already happened, so the
  response falls back to the current year.
- **`period`** in the response is `{ key, from, to, months }` (the dates are inclusive, `months` is always 12).
- **Overview row.** `periodTotal` is the subscription's cost over the period, rounded once to the currency's minor unit.
  `activeInPeriod` is true when at least one day of the period was chargeable (inside the start and end dates and outside every
  pause). `normalizedMonthly` and `normalizedYearly` are unchanged: they describe the **current** price, not the period.
- **Totals.** One line per currency, never combined: `{ currency, minorUnit, total, monthlyAverage, activeCount }`. `total` is the
  exact sum of the subscriptions' period costs rounded **once**; `monthlyAverage` is that unrounded sum divided by 12, rounded once.
  `activeCount` counts the non-removed subscriptions with at least one chargeable day in the period, so an ended or not-yet-started
  subscription counts when it was charged inside the period and a subscription paused for the whole period does not.
  The old `monthly` and `yearly` names are gone. A currency whose subscriptions had no chargeable day keeps its line with `0.00`
  and an `activeCount` of 0.
  Because the panel rounds the sum and each row rounds itself, a total can differ from the sum of the displayed rows by one minor unit.
- **The calculation.** A subscription's period total is the sum of its **charges** dated inside the period (both ends
  inclusive); nothing is prorated by the day. The first charge is on the start date, then one every cadence (every N weeks, months
  or years), always counted from the anchor date, so month ends clamp (monthly from Jan 31 charges Jan 31, Feb 28, Mar 31,
  Apr 30). A charge costs the price entry in effect on its date. A price change with the same cadence keeps the schedule; a
  cadence change restarts it on that entry's `effectiveFrom`. A charge dated inside a pause is skipped, and the schedule restarts
  on the resume date, which is charged; an open pause has no further charges. The end date is inclusive. Nothing is rounded
  inside the calculation.
  - Example: 100 a month from Jan 1 and 120 a month from Jul 1 gives `6 * 100 + 6 * 120 = 1320.00` for 2026.
  - Example: a yearly 1200 charged on 2025-03-15 counts in 2025 and again in 2026 (on 2026-03-15). *Next 12 months* lists the
    charges that will fall inside it.
  - A pause shorter than the cadence adds a charge: the resume date is charged and becomes the new anchor.
  - `activeInPeriod` and `activeCount` are unchanged. A subscription with chargeable days but no charge in the period has a
    total of `0.00` and still counts.
- **Changed in this release.** Period totals now count charges, not prorated days, so the headline figures change (the rows,
  the group totals, the overview total and monthly average, the detail page and the MCP read tools). A subscription whose price
  never changed can show a different figure; a weekly one now counts 52 or 53 charges. *Next 12 months* is a cash-flow forecast
  of the charges that will fall in the window, not a per-day accrual. There is no data migration: the new rule applies on the
  first request after deploy. Normalized monthly and yearly figures, activity, events and storage are unchanged.
- **Removed subscriptions** are not in the response. The detail `period`, `periodTotal` and `pauseHistory` are always present;
  `pauseHistory` is chronological and is not filtered by the period.

### Pause periods

A pause is a date range `[pauseDate, resumeDate)`: `pauseDate` is the first day that is not charged and `resumeDate` the first
day charged again. A period without `resumeDate` is open. Adjacent periods (one resumes the day the next pauses) are allowed.

- **Validation (`400`, field errors on `pauseDate` / `resumeDate`).** `pauseDate` is required and both are `yyyy-MM-dd`. Neither
  date may be after today (UTC), `resumeDate` must be after `pauseDate`, periods must not overlap, and only the latest period can
  be open. A pause may lie before the start date or after the end date: it simply changes nothing there.
- **Pipeline.** The three endpoints use the same order as the price endpoints: malformed id `404`, `If-Match` missing `428` or
  malformed `400`, body and field shape `400`, removed or unknown subscription `404`, stale version `412`, invariants, then the append
  (`412` if another writer won the race). A malformed or unknown `periodId` is `404`. Ids are 32 lowercase hex characters, or
  `legacy-n` for a period rebuilt from the old events (below).
- **The buttons keep their behaviour.** `pause` on a subscription that is already paused, and `resume` on one that is not, are
  `409` `invalid-subscription-state` with `currentVersion`, as before. `resume` on the day the pause started removes the period
  (a zero-length pause is not allowed), otherwise it closes the open period with today's date. The stale-version check still runs
  before the state rule, so a stale `If-Match` answers `412`, not `409`.
- **Status.** `paused` (row and detail) is true when today is inside a pause period, whatever the start and end dates say, so the
  UI can still offer Resume. `status` is `paused` only when the subscription would otherwise be `active`: `not-started` and
  `ended` win over a pause.
- **The calendar feed** is unaffected: a paused subscription still bills until it is cancelled.

### Data and rollout

Pausing used to be a flag set by two events. Those events, `subscription.paused.v1` and `subscription.resumed.v1`, stay replayable
forever and are now read into periods with the ids `legacy-1`, `legacy-2`, ... (the order of the old pause events, never
reused). Their instants become dates in the **household time zone**, clamped to today (a date later than today cannot have happened).
A legacy pair that ends up with `resume <= pause` is a zero-day pause: it never changed a charge and is dropped. A legacy resume with
no open pause is ignored. New actions write `subscription.pause_period_added.v1`, `...changed.v1` and `...removed.v1`.
There are now sixteen subscription events in all.

**Deploy order (this matters).**

1. **Take a database backup.** This is the point of no return, see below.
2. Run the migrator: `admin db migrate` (no schema change is expected, but it is the normal first step).
3. Run `admin projections rebuild` with the migrator connection **using the new binary**, before the new API takes traffic (or keep
   the API stopped until it has finished). Existing snapshots lose `paused`/`pausedAt` and gain `pausePeriods`; they still load, but
   show every subscription as not paused (and an empty pause history) until the rebuild, so period totals would charge paused days.
   Writes stay correct in that window because decisions replay the events, but reads are stale.
4. Start the new API.

**The rebuild prints a one-line summary** after the three document counts, so an operator can compare before and after:

```
pause-rebuild converted=N dropped_zero_day=N orphan_resumes=N zone_fallback=N
```

`converted` is the number of legacy pause periods turned into dated periods, `dropped_zero_day` the zero-day pairs that were dropped,
`orphan_resumes` the legacy resumes that found nothing to close, and `zone_fallback` is `1` when the stored household time zone could
not be resolved on this server and UTC was used (the same fallback and warning as in the API).

**Verify after the rebuild.** Open a subscription you know was paused before the deploy: `GET /api/subscriptions/{id}` must show
`paused: true` (if it is still paused) and a non-empty `pauseHistory` containing a `legacy-n` period, and the overview totals must
exclude its paused days. A subscription that was paused and resumed shows the closed period in its history.

**Rolling back.** The new events are not known to the previous binary: once a `subscription.pause_period_*.v1` event exists, an older
binary fails stream reads with `UnknownSubscriptionEventAliasException` (`Unsupported subscription event`). The point of no return is
the **first pause action after the new API starts**. Before that, rolling back means redeploying the old binary and running
`admin projections rebuild` with it. After it, the only way back is to restore the backup from step 1 and lose the writes made since.
Deploy the backend before or together with the frontend: the new UI reads `period`, `periodTotal` and `total` / `monthlyAverage`, which
the old backend does not send, and the old UI reads `monthly` / `yearly`, which this backend no longer sends. The SPA is served by the API, so they ship together.

## Calendar reminders

A subscription can carry a **cancel-by** deadline. The household can subscribe a calendar app to a private iCal feed that
holds two reminders per deadline: one 24 hours before and one at the deadline. Nothing is sent by the server; the calendar app
polls the feed.

| Endpoint | Success | Notes |
| --- | --- | --- |
| `GET /api/household/time-zones` | `200` `{ "timeZones": [...] }` | the server's own zone list; the only source the selector uses |
| `PUT /api/household/time-zone` | `200` household, new `ETag` | body `{ "timeZoneId" }`; needs `If-Match`; `400` on `timeZoneId` for an invalid id |
| `POST /api/household/calendar-feed` | `200` `{ household, feedPath }`, `Cache-Control: no-store` | creates or **rotates** the link; `feedPath` is shown once and never again |
| `DELETE /api/household/calendar-feed` | `200` household | revokes the link; a no-op when none is active |
| `GET\|HEAD /calendar/{secret}/subscribed.ics` | `200` `text/calendar; charset=utf-8` | anonymous; every failure is the same `404` |

The household writes use the same `If-Match`, `X-CSRF` and `Origin` rules as `PUT /api/household/name`. `GET /api/household`
carries `timeZoneId` and `calendarFeed { enabled, rotatedAt }`, never the secret or its hash.

- **Events.** Four new aliases, all new, so no existing v1 payload changed and no upcaster exists:
  `household.time_zone_changed.v1`, `household.calendar_feed_rotated.v1`, `household.calendar_feed_revoked.v1` and
  `subscription.cancel_by_changed.v1`. Each has a golden fixture under `tests/Subscribed.UnitTests/Fixtures/events`.
- **The deadline on the wire.** `cancelBy` is a **local wall-clock string in the household time zone**, `yyyy-MM-ddTHH:mm`
  (seconds are accepted; an offset or `Z` is rejected), which is what a `datetime-local` input produces. Responses carry
  `cancelBy` (the local rendering) and `cancelByInstant` (UTC, ISO with `Z`). The server converts, so DST logic lives in one tested place.
  The stored value is the UTC instant. `PUT` is a full replace: **an omitted or null `cancelBy` clears the deadline**, the same rule
  as `unsubscribeUrl`. A stale cached SPA bundle that does not know the field therefore clears it on the next save: reload open tabs after the deploy.
- **Rules.** The local date of `cancelBy` must not be before `startDate` (`400` on `cancelBy`). The check runs only when `cancelBy` or
  `startDate` is part of the change, so a rename is never blocked by an older deadline, for example after a zone change. A save that
  resubmits the unchanged local string emits no event, so it cannot move the deadline.
- **Time zone semantics.** The household zone is an IANA id from the server list (`UTC` by default for existing households).
  Windows ids, path-like input and unknown ids are rejected. **Changing the zone does not move stored instants**: the
  deadline stays the same moment and its local wall time in the form changes with the zone. If the stored zone id cannot be
  resolved on a server (a tzdata change, an image without tzdata) the subscription endpoints and the feed fall back to UTC and
  log a warning with the household id only.
- **DST behaviour.** A local time that does not exist (the spring-forward gap) is rejected with an error on `cancelBy`. A
  local time that happens twice (the fall-back overlap) resolves to the **earlier** instant, the safe side for a deadline.
  In the feed, times are written as `DTSTART;TZID=<zone>` with a generated `VTIMEZONE` that lists the actual offset transitions
  (no `RRULE`). An event whose instant falls in an overlap is written in UTC instead, so it can never be read two ways. An event
  more than ten years ahead is also written in UTC.
- **Feed content.** An eligible subscription is not removed, has `cancelBy` at or after now, and is not ended on today's date in the
  household zone. Paused subscriptions are included, since a paused subscription still bills until cancelled. Each yields two events
  of 15 minutes: UID `<subscription-id>-cancel-24h@subscribed` and `<subscription-id>-cancel-at@subscribed`, `SEQUENCE` = the
  subscription's stream version, so clients update instead of duplicating. No `VALARM`, no `RRULE`. Once `cancelBy` has passed,
  both events disappear.
- **Privacy: what the feed exposes.** Only the subscription **name** and the **dates**. The summary is `Cancel <name>` and
  `Cancel <name> now` (or the Danish equivalents). No notes, prices, categories, links or members. Anyone who holds the link
  can read those names and dates, so treat the URL like a password. The panel on the household page says the same.
- **`lang` parameter.** `?lang=da` or `?lang=en` picks the summary language. Anything else (unknown, empty, repeated, longer than 8
  characters) falls back to `en`. The frontend adds the active UI language when it builds the URL.
- **Secret scheme.** The secret is 256 random bits, base64url (43 characters). The household event stream stores only
  `SHA-256(secret)` as 64 lower-case hex characters, so nothing can be recovered from the database and no server key is involved:
  Data Protection key loss or rotation cannot break or revive a URL. The raw secret exists only in the rotate response. A lost URL
  means **rotate**; the old link stops working at once. Rotate and revoke are household events and each logs one Information
  line with the household id only (no secret, no hash).
- **Rotate and revoke.** Rotating is deliberately not idempotent: two clients rotating at once each ask, and only the later
  write (`If-Match`) wins, the other gets `412`. Revoke, or rotate after a leak, is the response to a leaked link.
- **One answer for every failure.** A wrong, revoked, rotated-out and malformed secret all give the same `404` problem body
  (never the SPA index), with `Cache-Control: no-store`. A secret that is not exactly 43 base64url characters is answered before
  any database read. Hash comparison is constant time. A database failure is a `503`, never "wrong secret". Responses also carry
  `X-Robots-Tag: noindex` and `Content-Disposition: inline; filename="subscribed.ics"`.
- **Never log the secret.** The application logs the route template `/calendar/{secret}/subscribed.ics`, not the path (tests
  assert that no log line contains the secret). **The reverse proxy must not log the path of `/calendar/`** (or must
  mask it): the URL is the credential, and a proxy access log would keep every secret in clear text. Use the same care for any
  log shipper or CDN in front of the app.
- **Readiness and tzdata.** Time zones need tzdata in the runtime image. The `mcr.microsoft.com/dotnet/aspnet` image has it. When the
  server lists no zone other than `UTC`, the app logs a startup warning and `/health/ready` reports the process-wide check
  `timeZones` as **`Degraded`** (top-level `status` `Degraded`, HTTP **200**, never `Unhealthy`), because UTC households still work. It
  does not look at any household's zone.

**Rollout.** No new table, no grant and **no schema version change**: `SchemaVersion.Current` and `grants.sql` are as they were,
and `admin db migrate` is not required for this release.

1. Take a database backup before deploying, as for the
   [`household.member_label_changed.v1`](#admin-cli) rollout note above, which is the precedent.
2. Deploy the new version to **every** instance before anyone uses the time zone, `cancelBy` or feed UI. An old instance that loads a
   stream holding a new event fails with `UnknownEventAliasException` (stored events are never skipped).
3. Reload open browser tabs (see the stale bundle note above).

**Roll forward only after first use.** Once a `household.time_zone_changed.v1`, `household.calendar_feed_*` or
`subscription.cancel_by_changed.v1` event exists, an older binary cannot read that stream. Rolling back means restoring the backup
taken before the new version served traffic; changes made after it are lost.

**Existing data.** Existing streams and snapshot rows are valid as they are: a household view without the new keys loads as UTC with
the feed disabled, a subscription snapshot without `cancelBy` loads as no deadline, and `admin projections rebuild` reproduces the same
state from the events.

**Monitoring.** Watch the rate of `404` on the route template `/calendar/{secret}/subscribed.ics` (the request log carries the
template and the status). A spike means probing, or a stale link in a calendar client. Rotate and revoke show up as the Information
log lines above. No rate limiter is added: a well-formed but wrong secret costs one household view read.

## Payment options

A household keeps its own payment options (a card, PayPal, MobilePay/Vipps, anything) and can record which one pays each
price entry. History is kept: the option belongs to a price entry, so a later price entry can name a different option. The
read model exposes `paymentOptionId` on `currentPrice` and on every `priceHistory` row, so charges can later be grouped by it.

| Endpoint | Success | Notes |
| --- | --- | --- |
| `GET /api/payment-options` | `200` `{ "options": [...] }` | every option, removed ones included (`removed: true`), by name |
| `GET /api/payment-options/suggestions` | `200` `{ "suggestions": [...] }` | a static list of the valid brand ids: `paypal`, `visa`, `mastercard`, `dankort`, `mobilepay-vipps` (one MobilePay/Vipps entry) |
| `GET /api/payment-options/{id}` | `200` with an `ETag` | `404` for an unknown, malformed or other-household option |
| `POST /api/payment-options` | `201`, `Location` and `ETag` | body `{ "name", "label", "brand" }` |
| `PUT /api/payment-options/{id}` | `200` with a new `ETag` | needs `If-Match`; `404` on a removed option; a full replace, so an omitted `brand` clears it |
| `DELETE /api/payment-options/{id}` | `204` | needs `If-Match`; a soft remove |

Writes use the same order as the subscription writes: malformed id `404`, `If-Match` missing `428` or malformed `400`, body
`413`/`415`/`400`, field shape `400`, then unknown, removed or other-household option `404`, stale version `412`.

- **Brand.** An option has an optional `brand`: the request body takes it and every response returns it, `null` when none is set.
  It is one of the five ids above (`paypal`, `visa`, `mastercard`, `dankort`, `mobilepay-vipps`); an unknown value is `400` with
  `errors.brand`. `PUT` is a full replace, so a body without `brand` clears it. A suggestion id is the brand id, so choosing a
  suggestion stores that brand. A removed option keeps its brand. Brands without a licensed logo show the generic card icon; see
  `frontend/public/logos/LICENSES.md`.
- **Events.** `payment_option.created.v1`, `payment_option.changed.v1` and `payment_option.removed.v1`, one stream per option
  (`paymentoption-<id>`), with a self-aggregating inline snapshot `payment_option_view`. These aliases are registered only in
  `PaymentOptionEventTypes.ByAlias`, not in `SubscriptionEventTypes.ByAlias`.
- **The link to a price entry** is a new event, `subscription.price_entry_payment_changed.v1`. No existing v1 event changed, so
  the existing golden fixtures are byte-identical and old streams replay unchanged. A price entry request carries an optional
  `paymentOptionId`: omitted or `null` means "no option" (full replace, like `catalogId`), and the bundled frontend always sends the key.
  The details `PUT` sets or clears the option only through its optional `paymentOption` object (next bullet); without it, it neither
  sets nor clears one. `Version` rises by one per event, so a `PUT` that changes both price and option raises the stream version by 2:
  use the returned `ETag`.
- **Setting the option from the Edit form (issue #39).** `PUT /api/subscriptions/{id}` takes an optional
  `paymentOption: { "id": "<option id>" | null }` next to the details. It is opt-in, unlike the full-replace fields: omitted or
  `null` leaves every price entry alone, so a stale client that does not know the field cannot clear anyone's option. `{ "id": null }`
  means None, and `{}` (an object without `id`) is `400` on `paymentOption`. A different option than the current entry's applies
  **from today** (UTC, like every other flow): if the current entry started before today, a new entry starting today copies its amount
  and cadence and takes the option; if it starts today (or the subscription has not started yet), that entry is updated in place.
  Upcoming entries get the option as well. The same option as the current entry changes nothing and keeps the version. The change is
  judged against the current entry only. Details and the option are one decision and one append, so either all of it is stored or none
  of it. An ended subscription (end date before today) rejects a *different* option with `400` on `paymentOption`; with an unchanged
  or omitted option, its details still save. Only an option the save assigns is checked (`400` on `paymentOptionId`), so sending a
  removed current option unchanged is fine. No new event type, no projection change and no schema version change. One log line
  `subscription.update paymentOptionChange=<none|set|cleared> priceEvents=<n>` (no ids) tells an Edit-driven change apart from Correct
  and Add price.
- **A new assignment** must name an existing, non-removed option of the household (`400` on `paymentOptionId`); an unchanged
  reference to a since-removed option stays allowed, so old entries remain editable. The check runs after the `404` and `412` checks.
  A concurrent removal between the check and the append is accepted: the id still resolves, shown as removed.
- **Removal is a soft remove.** A removed option is hidden from pickers and cannot be assigned, but it keeps resolving by id, so
  history is never rewritten. Renaming or relabelling applies everywhere the option appears, old rows included.
- **Card numbers are never stored.** A name or label with a run of **13 or more digits** is rejected with `400`, where any Unicode
  decimal digit counts (fullwidth and Arabic-Indic too), a letter resets the run and spaces, dashes, dots, slashes and underscores
  do not. So "4111 1111 1111 1111" is rejected, while "Visa ·· 4242", "Last 4 digits" and a 12-digit reference pass. The rule is
  deliberately conservative: a legitimate name or label with a long reference number is rejected too. The `400` carries a fixed
  message and never the input. A name is 1-40 characters and a label at most 40, neither with control characters.
- **Nothing is logged but reason codes.** The name and label are never logged. The signals are `payment_option.created` and
  `payment_option.removed` (with the opaque option id) and `payment_option.rejected` with one reason code:
  `card_number_like`, `invalid_length` or `control_characters`. Support can use the reason code to explain a rejected label.
- **Frontend.** `/payment-options` manages the options, and the add form, the edit form and the price-entry form of the detail page
  have an option select. The edit form hides it for an ended subscription and when the options cannot be loaded, and sends
  `paymentOption` only when the member changed it. A client-side card-number check gives early feedback only: the server rule is the authority.

**Rollout order.** Schema version 3 adds `mt_doc_payment_option_view` and its grant, so:

1. Take a database backup.
2. Run `admin db migrate` **before** the new app version starts. Until it has run, readiness reports
   not-ready (`schema-object-missing:mt_doc_payment_option_view`, and `schema-version-mismatch` once the table exists) and the app
   does not take traffic, so a skipped migration fails visibly at readiness instead of with `42501` on the first request.
3. Start the new app version.

**Rollback.** Redeploying the old binary after `db migrate` is **not supported**. `ReadinessProbe` reports
`schema-version-mismatch` whenever the stored version differs from `SchemaVersion.Current` (the check is deliberately strict, not
`>=`, so it keeps catching a skipped migration for every future version), so an older binary never becomes ready. Once an option has
been assigned, `subscription.price_entry_payment_changed.v1` events exist and an older binary cannot read those streams
(`UnknownSubscriptionEventAliasException`). To roll back, restore the backup taken before `db migrate` and redeploy the older
binary. Changes made after the migration are lost on restore.

**Existing data.** Existing streams and snapshot rows are valid as they are: a stored subscription snapshot without
`paymentOptionId` on its entries loads as no option, and `admin projections rebuild` reproduces both view tables from the events.

**Edit form rollout (issue #39).** No migration, no projection rebuild and no pipeline change: the SPA is copied into the API
`wwwroot` by `deploy/Dockerfile` and `.github/workflows/release.yml` publishes one image, so a new SPA does not meet an old backend
from the same image. Two accepted limitations:

- **UTC "today".** The new entry starts on the UTC date, like every other flow, so for a user in Copenhagen a save shortly after
  midnight local time (00:00 to 01:00 or 02:00) creates an entry dated the previous local day, and the "applies from today" hint
  can be a day off.
- **Mixed versions.** An old cached SPA against the new backend is safe because `paymentOption` is optional. A new SPA against an old
  backend (a rolling restart window) silently drops the option, because unknown members are skipped
  (`UnmappedMemberHandling.Skip`, `SubscriptionEndpoints.cs`). Reload open tabs after the deploy.

**Brand rollout (issue #38).** The brand is an optional field on the existing payment option events, so there is no schema version
change, no migration step beyond the one for payment options above and no projection rebuild: an option stored without a brand
loads as `null`. Two risks to know:

- **Stale tab.** Reload open tabs after the deploy. `PUT` is a full replace, so a tab that still runs the old frontend sends no
  `brand` when it renames an option and so clears the stored brand.
- **Serializer tolerance is unverified.** Whether the Marten document serializer of an older binary tolerates the extra `brand`
  member in stored payment option events and snapshots has not been verified; do not roll back to a binary older than this change
  without testing it against a copy of the data.

## Subscription catalog

A curated, read-only catalog of known services lives in
`src/Subscribed.Subscriptions/Catalog/catalog.json`, an embedded resource. It is loaded and validated once at startup
(`Catalog` is a singleton); invalid data stops the process, and one log line reports the service count and the oldest
`lastVerified`. Nothing is fetched automatically and catalog data never overwrites household data. How to add or update an
entry, and what counts as verification: [`docs/subscription-catalog.md`](../docs/subscription-catalog.md).

**`GET /api/subscriptions/catalog`** (household members only, `Cache-Control: no-store`) returns
`{ services, defaultCountry }`. Services and their plans keep the file order. Each service has `id`, `name`, `category`,
`logoUrl` (or null), `lastVerified` and `plans`; each plan has `country`, `name`, `currency`, `minorUnit`, `amount` (a decimal
string), `cadenceUnit`, `cadenceCount` and `upcomingChange` (`{ amount, effectiveFrom }` or null). `sourceUrl` is not exposed.

**Linking a subscription.** `POST /api/subscriptions` and `PUT /api/subscriptions/{id}` accept an optional string `catalogId`;
responses carry `catalogId` and `logoUrl` on the overview rows and on the detail.

* The id is trimmed; an empty value means no link. Its shape is lowercase kebab-case, at most 64 characters.
* An unknown id is a 400 with the error under `catalogId`. On `PUT` the id is only checked when it differs from the stored one,
  so a subscription whose catalog entry was removed can still be edited without touching its link.
* `PUT` keeps its full-replace semantics: **an omitted or null `catalogId` unlinks**. The frontend always sends it. An older
  frontend that omits it would unlink; the frontend and the backend ship together, so this is accepted.
* The link is stored as the event `subscription.catalog_linked.v1` (`catalogId`, null for unlinked). An add with a catalog id
  appends `subscription.added.v1` and `subscription.catalog_linked.v1` in one write. No existing event shape changed.
* A stored id that is no longer in the catalog never breaks a read: `catalogId` is returned as stored, `logoUrl` is null, and the
  API logs a warning that names the subscription id and the catalog id (the detail logs one per read, the overview at most one
  per request).

## Configuration (validated before the host starts)

| Key | Rule |
| --- | --- |
| `App:PublicOrigin` | absolute, no path/query; https (http only in Development) |
| `App:KnownProxies` | optional comma list of IPs/CIDRs; forwarded headers are honoured only from these |
| `App:SpaRoot` | optional; default `<content root>/wwwroot` (the image copies `frontend/dist/subscribed/browser` there) |
| `Oidc:Authority` | absolute https (http only in Development), ≤ 200 chars |
| `Oidc:ClientId`, `Oidc:ClientSecret` | required; the secret only via env/key-per-file |
| `Oidc:IdpLogout` | `ClientId` (default) or `None` |
| `ConnectionStrings:Subscribed` | app role (required for the web host) |
| `ConnectionStrings:SubscribedMigrator` | migrator (`admin db migrate|patch`, `admin projections rebuild`) |
| `Mcp:Enabled` | optional boolean, default `true`; `false` unmaps `/mcp` and makes `POST /api/household/mcp-tokens` answer `409 mcp-disabled`; listing and revoking tokens keep working; env `Mcp__Enabled` |
| `Database:Schema` / `Database:AppRole` | `^[a-z_][a-z0-9_]{0,62}$`; schema default `subscribed`; AppRole required for migrate |

Sources: `appsettings.json` (non-secret defaults only), environment variables (`Section__Key`),
key-per-file from `/run/secrets` (or `SUBSCRIBED_SECRETS_DIR`), file name `Section__Key`. Invalid
configuration prints one stderr line with the **keys only** and exits 1. There are no production
fallback credentials.

```sh
dotnet backend/src/Subscribed.Api/bin/Release/net11.0/Subscribed.Api.dll --check-config   # exit 0/1
```

## Admin CLI

`Subscribed.Api admin <command>` (`dotnet run --project backend/src/Subscribed.Api -- admin …`, or
`docker compose -f deploy/compose.yml run --rm subscribed admin …`). Exit codes: 0 ok, 1 invalid
configuration, 2 usage/domain error, 3 conflict (e.g. already initialized), 4 database error.

| Command | Role | Effect |
| --- | --- | --- |
| `db migrate` | migrator | Marten DDL (diff, never drops), `schema_migrations` version, then re-applies `grants.sql` |
| `db patch --output <file>` | migrator | writes pending DDL for DBA review; executes nothing |
| `projections rebuild` | migrator | deletes the household, subscription and payment option view documents and reprojects each from events (prints the three counts, and the `pause-rebuild converted=N dropped_zero_day=N orphan_resumes=N zone_fallback=N` summary after the subscription count, see "Period totals and pause periods") |
| `household init --name <n> --owner-subject <sub> --owner-label <l>` | app | creates the household and grants the first member |
| `household grant --subject <sub> --label <l>` | app | grants membership (no self-registration exists anywhere) |
| `household revoke --member-id <id>` | app | revokes; effective on the member's next request; the last member cannot be revoked |
| `household relabel --member-id <id> --label <l>` | app | changes a member's display label; member id, subscriptions and history are unaffected; an unchanged label is a no-op (no event, version unchanged); unknown member ids and invalid labels exit 2 |
| `household show` | app | lists members, ids and subjects |

Household changes are stored as events in the `household-default` stream: `household.created.v1`,
`household.renamed.v1`, `household.member_granted.v1`, `household.member_revoked.v1` and
`household.member_label_changed.v1`. Members are relabelled over HTTP with
`PUT /api/household/members/{memberId}/label` (body `{"displayLabel": "…"}`, `If-Match` required,
the same authorization and concurrency rules as `PUT /api/household/name`; 404 `not-found` for an
unknown member) or with `household relabel`.

> **Rollout note: roll forward only.** Once the first `household.member_label_changed.v1` event is
> stored, a binary without that alias cannot load the household: `RehydrateAsync` throws
> `UnknownEventAliasException` (alias `household.member_label_changed.v1`) on every household load,
> which also breaks authentication/membership checks, and clients see a generic 500 (the stream id is
> not logged). Deploy the new version first and do not relabel anyone until the release is settled.
> Rolling back the binary is not supported; recovery is redeploying the new version.

The issuer stored with a member is `Oidc:Authority` without trailing slash; the subject is the
`sub` a denied user sees on the access-denied page (`/bff/session` `not-member` state).

## Local development

### Database setup from `.env`

Run this inside the Dev Container (or on a host with Python 3, the pinned .NET SDK,
and PostgreSQL 16+ `psql` on `PATH`):

```sh
cp -n .devcontainer/.env.example .devcontainer/.env
# Edit .devcontainer/.env: keep the existing POSTGRES_* administrator credentials,
# and set distinct SUBSCRIBED_APP_PASSWORD and SUBSCRIBED_MIGRATOR_PASSWORD values.
python3 scripts/setup-database.py
# Or: python3 scripts/setup-database.py --env-file /absolute/path/to/this/repository/.env
```

Install the PostgreSQL client if `psql` is missing (`sudo apt-get update && sudo
apt-get install postgresql-client` on Ubuntu). The server must already be running.
`POSTGRES_USER` needs database/role creation privileges and permission to grant
membership in the migrator role (the local PostgreSQL container administrator
has these). `POSTGRES_HOST`/`POSTGRES_PORT` default to `localhost:5432`;
`POSTGRES_DB` is the administrator connection database, **not** the application
database. An existing volume retains its original administrator credentials.

The script creates the dedicated `SUBSCRIBED_DB` (default `subscribed`), separate
app/migrator roles, and the schema; runs `admin db migrate` including Data
Protection key tables and grants; verifies app-role access; then saves the runtime
connection and `App:PublicOrigin=http://localhost:5080` in .NET **development
user-secrets**, outside the repository. Restart
the debugger afterward. No connection-string edits to tracked appsettings are
needed. Environment variables and key-per-file secrets still take precedence;
remove stale connection overrides if they point at another database.

Re-running preserves data, reapplies migrations/grants, and updates the two role
passwords from `.env`. Stop the local backend before rotating passwords. Existing
databases/schemas must be owned by the configured migrator; elevated roles or roles
with memberships are rejected. This is a **local development** script, not a
shared-server provisioner. No databases, tables, or roles are dropped.

Dotenv values are literal `KEY=value`, optionally single/double quoted, with
optional `export` and comments. There is no shell execution, variable expansion,
escape processing, or multiline-value support. Never commit the real `.env`.
The selected file must be named `.env` and resolve inside this repository;
paths and symlinks escaping the repository are rejected.
The migrator password stays in `.env`, not runtime user-secrets. For subsequent
manual migrations, supply `ConnectionStrings__SubscribedMigrator` separately or
rerun the setup script.

### Starting the application

The Dev Container starts a local Keycloak on port 8180; see
[`docs/dev-environment.md`](../docs/dev-environment.md#keycloak-sign-in) for
its bootstrap credentials and synthetic-user setup. The standalone Keycloak
command below is an alternative, not an additional service.

```sh
# PostgreSQL: any PG ≥ 16. Create the roles/schema once with deploy/postgres/provision.sql (local cluster only).
export ConnectionStrings__SubscribedMigrator='Host=localhost;Database=subscribed;Username=subscribed_migrator;Password=…'
export ConnectionStrings__Subscribed='Host=localhost;Database=subscribed;Username=subscribed_app;Password=…'
export ASPNETCORE_ENVIRONMENT=Development
export App__PublicOrigin=http://localhost:5080             # already saved by setup-database.py
dotnet run --project backend/src/Subscribed.Api -- admin db migrate
export KC_DEV_ADMIN_PASSWORD="$(openssl rand -hex 16)"
docker compose -f deploy/compose.dev.yml up -d keycloak     # optional
bash scripts/dev-keycloak-users.sh                         # standalone Keycloak only; prints client secret and users
export Oidc__ClientSecret='<printed by scripts/dev-keycloak-users.sh>'
npm --prefix frontend run build
dotnet run --project backend/src/Subscribed.Api          # frontend + backend at http://localhost:5080
```

The default public origin and OIDC callback use port 5080; no Angular server is
needed. For optional frontend hot reload, start the backend with
`App__PublicOrigin=http://localhost:4200`, run `npm --prefix frontend start` in
another terminal, and browse port 4200. The local Keycloak client permits both
callback origins. Existing realms are not re-imported: re-run
`scripts/dev-keycloak-users.sh` to update their callback registrations (this also
resets synthetic user passwords).

## MCP server

The MCP server lets a household member's AI assistant read and change subscriptions through 20 tools. The user-facing
description (creating a token, connecting Claude Code, the tool table, the security model) is in
[`docs/mcp.md`](../docs/mcp.md); this section records what the backend does.

| Endpoint | Success | Notes |
| --- | --- | --- |
| `POST /mcp` | `200` `text/event-stream` (one JSON-RPC message), `202` for a notification | Streamable HTTP, stateless; `McpBearer` authentication only; 64 KB body cap (`413`) |
| `GET /mcp`, `DELETE /mcp` | `405` with `Allow: POST` | after the token check; `401` without a valid token |
| `GET /api/household/mcp-tokens` | `200` `{ tokens: [{ id, name, createdAt, lastUsedAt }] }` | the signed-in member's active tokens; never a secret or hash |
| `POST /api/household/mcp-tokens` | `201` `{ household, token, secret }`, `Cache-Control: no-store` | body `{ name }` (1 to 64 characters); `secret` is shown once; `409` `too-many-tokens` (20 active per member) and `409` `mcp-disabled`; needs `X-CSRF`, no `If-Match` |
| `DELETE /api/household/mcp-tokens/{tokenId}` | `200` `{ household }`, new `ETag` | revokes one of the member's own tokens; `404` for an unknown id; needs `X-CSRF` |

The token endpoints use the cookie session (`BFF`) and the `X-CSRF` and `Origin` rules; they reject an MCP
token because the `McpBearer` scheme is not part of their policy, and `/mcp` rejects a cookie because only the `McpMember`
policy (which lists `McpBearer` alone) guards it.

- **Authentication.** The `McpBearer` scheme reads only `Authorization: Bearer <token>`, finds the token in the household view,
  and requires its member to be active. It is registered next to the BFF scheme but is never a default scheme. Every
  failure (missing, malformed, unknown or revoked token, removed member) is one `401` `problem+json` with `WWW-Authenticate: Bearer`;
  a database failure is a `503`. The matcher compares against **every** stored token with a constant-time comparison.
- **Secret scheme.** The same as the calendar feed: 256 random bits as base64url (43 characters), only `SHA-256(secret)` as
  64 lower-case hex characters is stored, the public token id is 16 lower-case hex characters.
- **Events.** `household.mcp_token_created.v1` (token id, member id, name, secret hash, created at) and
  `household.mcp_token_revoked.v1`. Both are new aliases with golden fixtures. An older application version throws
  `UnknownEventAliasException` on a stream that holds them, see the rollout note in [`deploy/README.md`](../deploy/README.md#mcp-rollout-is-one-way-once-a-token-exists).
  Subscription events carry a `via` marker (`mcp` or none) that the detail DTOs expose per price entry and pause period.
- **Database.** One new Marten document, `mcp_token_use` (table `mt_doc_mcp_token_use`), holds the last-used time of each token;
  the app role gets `SELECT, INSERT, UPDATE` on it in `grants.sql` (no DELETE, so rows of revoked tokens stay). `SchemaVersion.Current`
  is **4**, so `admin db migrate` must run before the new app starts. Last-used is written detached, at most once per token per
  five minutes, so a failing write never fails a request.
- **Logging.** The `Subscribed.Mcp` category writes one content-free line per tool call (tool, outcome, error code, token id,
  correlation id) and one per `401` class; no line carries arguments, results, the header, a secret or a hash. The
  `ModelContextProtocol` category is raised to `Critical` because the SDK logs exception messages.
- **Pinned package.** `ModelContextProtocol.AspNetCore` **2.4.0** (see the spike below).

### MCP SDK spike (issue #55, WP2)

Outcome: **the official SDK path is kept** (no fallback to a hand-rolled JSON-RPC handler). Everything below was observed against
the running host in `Subscribed.Api.Tests` (`McpEndpointApiTests`), except where it says "not verified".

| Item | Result |
| --- | --- |
| Package | `ModelContextProtocol.AspNetCore` **2.4.0**, pinned `[2.4.0]` in `Directory.Packages.props` and referenced from `Subscribed.Api.csproj` only. It resolves `ModelContextProtocol` **2.4.0** and `ModelContextProtocol.Core` **2.4.0** transitively. The `packages.lock.json` of `Subscribed.Api`, `Subscribed.Api.Tests` and `Subscribed.UnitTests` (the projects that reference `Api`) were regenerated. |
| (a) Restore and build | `dotnet restore --locked-mode` and `dotnet build` succeed on `net11.0` with `CentralPackageTransitivePinningEnabled`, with `-warnaserror` analyzers on. |
| (b) Transport and content type | `app.MapMcp("/mcp")` with `WithHttpTransport(o => o.Stateless = true)` works. `initialize`, `tools/list` and `tools/call` all answer **`200` with `Content-Type: text/event-stream`**: one `event: message` whose `data:` line is the JSON-RPC message, plus `Cache-Control: no-store, no-cache` and `X-Accel-Buffering: no`. Nothing may assume plain JSON; a notification (no `id`) answers `202`. The test client accepts both framings. No `Mcp-Session-Id` is ever sent. |
| (c) Protocol negotiation | `initialize` returns the requested revision when it is supported (`2025-11-25`, `2025-06-18`, `2024-11-05`) and `2025-11-25` for an unsupported one. **Not verified here: MCP Inspector and Claude Code (`claude mcp add --transport http`)** were not run, because this build ran headless without those clients. The HTTP protocol exchange is covered by the tests; run both clients against a real deployment before announcing the feature. |
| (d) `HttpContext` in tools | `IHttpContextAccessor.HttpContext` is available inside tool methods in stateless mode (it is the request that carries the bearer principal), so `McpCaller` reads the member, the token id and the household view from it. `AddHttpContextAccessor()` is registered explicitly. |
| (e) Exceptions | The SDK does not swallow the body-cap exception: a chunked body over 64 KB is a `413` from the app's error boundary. For an exception thrown from a tool method the SDK answers `200` with `isError: true` and the text `An error occurred invoking '<tool>'.`, **but it logs the full exception, message and stack, at `Error` level** (category `ModelContextProtocol.Server.McpServer`); a missing or mistyped argument takes the same path. So (1) every tool body runs inside `McpToolRunner`, which catches everything itself and answers with the fixed `internal-error` body, and (2) `ConfigureLogging` raises the `ModelContextProtocol` category to `Critical`, so no SDK line carries an exception message or stack. The content-free `Subscribed.Mcp` lines replace them. |
| (f) `Origin` | The SDK does **not** validate the `Origin` header (a request with a foreign `Origin` and a valid token succeeds). That is acceptable because `/mcp` accepts only a bearer token, never a cookie, and a browser cannot attach the token to a cross-site request; no CORS policy exists. |
| (g) OAuth discovery after the `401` | Before the change `GET /.well-known/oauth-protected-resource` fell into the SPA fallback and answered the SPA HTML with `200`; a client that probes it would try to parse HTML as OAuth metadata. The host now answers a plain `404` problem for `/.well-known/oauth-protected-resource`, `/.well-known/oauth-authorization-server` and `/register` (and their sub-paths). It is a clean "not here", not OAuth support. How the two clients react was not verified. |
| (h) `GET` and `DELETE` | Stateless mode maps only `POST`. The host answers `GET /mcp` and `DELETE /mcp` with `401` without a valid token and `405` (`Allow: POST`) with one. Any other path under `/mcp` (and every method with `Mcp:Enabled=false`) is a `404` problem. |

Decisions this spike fixes for the downstream beads: tool names are `snake_case`; tools return a `CallToolResult` with one JSON text block
(camelCase, the web API's DTOs); domain errors are tool errors `{ code, title, errors?, currentVersion? }` with the web API's problem codes; an
unclassified failure is `{ code: "internal-error", title: "The request failed.", traceId }`.

## Tests

Prerequisites: .NET SDK 11.0.100 and a PostgreSQL 18 server reachable through
`SUBSCRIBED_TEST_DB`, an Npgsql connection string for a role with `CREATEDB` and `CREATEROLE`
(fallback: `POSTGRES_USER`/`POSTGRES_PASSWORD`/`POSTGRES_DB` on `localhost:5432`). If neither is
available or the server is unreachable within 30 s the suites **fail**, never skip.

Per test assembly the fixture creates exactly `subscribed_test_<8hex>_migrator`, `…_app` (random
passwords) and the template database `…_tpl`, migrated by the real `SchemaMigrator` + `grants.sql`.
The fixture explicitly grants its administrator SET/INHERIT membership in its own migrator role
(needed since PostgreSQL 16); the administrator does not need SUPERUSER.
Each test gets `CREATE DATABASE … TEMPLATE …_tpl` and runs as `…_app`. Only those exact objects are
dropped (per test `WITH (FORCE)`, at the end of the run, and from a ProcessExit hook). There is
deliberately **no** prefix-based startup sweep.

```sh
dotnet build backend/Subscribed.slnx -c Release -warnaserror
dotnet test backend/Subscribed.slnx -c Release --no-build
dotnet format backend/Subscribed.slnx --verify-no-changes
```

xUnit v3 runs through the VSTest adapter (`Directory.Build.targets` sets
`IsTestingPlatformApplication=false`), so no `global.json` test-runner section is needed.
OIDC tests use `StubIdentityProvider` (test assembly only) behind the OIDC handler's backchannel:
the complete authorization-code + PKCE + nonce + state flow runs; production has no test or
development authentication bypass.

## Known limitations

* `scripts/integration-check.sh` (Docker image build, AC18) has not been run here: no Docker daemon
  is available. Tests exercise discovery failure after login with a failing configuration manager,
  verifying that local logout still succeeds and the fallback is logged.
* Marten's .NET 11 compatibility is demonstrated by the tests, not declared upstream. See the
  event-store decision above before accepting this foundation for deployment.

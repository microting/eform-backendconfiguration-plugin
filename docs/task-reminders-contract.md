# Task reminders (mobile), contract version 1

A worker gets a push notification **10 minutes before each of today's tasks is planned to start**.
The web host plans the reminders (this plugin's `TaskReminderPlanner`); the background service
sends them through Firebase. This note is the contract between the server and the eForm app.

## Which tasks, who, when

- **Tasks:** today's open tasks **with a start time** (not all-day tasks), exactly the tasks the
  app's own task list shows for the worker (the same calendar read as `ListEvents` /
  `ListChanges`).
- **Today** is the property's local date. A property is in Danish time (`Europe/Copenhagen`)
  unless `Property.TimeZone` is set (an IANA id). Summer time is handled; times are stored in UTC.
- **When:** the reminder is due at planned start − 10 minutes. A task planned with less than
  10 minutes to go is announced at once; a task that has already started is not announced.
- **After the start:** a reminder already shown stays on the phone while the task is still open;
  it is withdrawn only when the task is finished, removed, moved or unassigned (owner decision).
- **Who:** every worker whose list shows the task, on **each of their phones that opted in**
  (below).
- **Changes:** finishing, removing, moving to another day or time, or unassigning a task cancels
  its pending reminder, or withdraws one already sent (a silent `task_withdrawn`, below). Moving
  it back plans it again. Renaming it updates a reminder not sent yet.

## Opt-in and capability

- `GetServerInfo.capabilities` contains `"task_notifications"` when the server plans reminders.
  `contract_version` is unchanged. It is advertised from the release that adds the planner
  (owner decision); reminders planned before the service's sender is deployed wait in the outbox
  and are sent, or expire at their start, once it is.
- The app opts in per install with `RegisterPushToken`:

  ```proto
  message RegisterPushTokenRequest {
    ...
    optional bool task_reminders = 5;
  }
  ```

  - `true`: this install receives task reminders. `false`: it does not (the app's push switch).
  - **Absent** (every older app): the stored choice is kept; a new install starts at `false`.
- **Old apps see nothing**: they never send the field, so they never get a task reminder, and the
  rest of `RegisterPushToken` behaves as before.

## App-icon badge

- `GetServerInfo.capabilities` contains `"task_badge"` when the server accepts the badge opt-in
  and counts open tasks. `contract_version` is unchanged.
- The app opts in per install with `RegisterPushToken`, independent of `task_reminders`:

  ```proto
  message RegisterPushTokenRequest {
    ...
    optional bool app_badge = 6;
  }
  ```

  - `true`: this install shows the open-task count on the app icon. `false`: it does not. On
    sign-out the app sends `task_reminders = false` and `app_badge = false`.
  - **Absent** (every older app): the stored choice is kept; a new install starts at `false`. A
    released app never sends it, so it never gets a badge.
- **The count** (per worker, across every property the worker is on): open **overdue** tasks
  (task tracker rows with `task_is_expired` and not completed) plus open tasks of **today** (the
  worker's list of today, not completed), each (`event_id`, `plan_day_key`) once. Upcoming days
  are not counted. The same reads and rules as the app's lists (`ListTaskTracker` and
  `ListEvents` for today); "today" is the property's local date, as for reminders.
- The planner recomputes it in its own pass for every worker with an opted-in install: when a
  task of one of the worker's properties changes (the same change capture as reminders), and at
  least every 15 minutes. A count is written only when every property of the worker was read
  successfully; otherwise the last count stays.

## Payloads (sent by the background service)

One FCM message per token. Ids are decimal strings, as on the gRPC and hub wires.

**Tag.** `tag = task:<event_id>:<plan_day_key>:<planned start in UTC as yyyyMMdd'T'HHmm'Z'>`,
for example `task:7:2026-11-23:20261123T0700Z` (at most 41 bytes). It is schedule-specific:
after a task is moved to another time, the withdrawal of the old reminder carries the old tag and
cannot remove the replacement. The same value is the Android notification tag, the APNs
collapse id and the `tag` data field of both payloads.

### `task_due` (visible), to every opted-in token of the worker

```
notification: { title: <task name>, body: "<local start time> · <property name>" }
data: {
  type: "task_due", v: "1",
  event_id: "<AreaRulePlanningId>", plan_day_key: "yyyy-MM-dd", property_id: "<PropertyId>",
  compliance_id: "<ComplianceId>"        // omitted when unknown
  planned_start_utc: "yyyy-MM-ddTHH:mm:ssZ",
  tag: "<tag>"
}
android: { priority: high, ttl: (planned start − now, minimum 1 s),
           notification: { channel_id: "tasks", tag: "<tag>" } }
apns: { headers: { apns-collapse-id: "<tag>", apns-expiration: "<planned start as epoch seconds>" },
        aps: { thread-id: "tasks" } }
```

- Transport expiry at the planned start: a reminder still undelivered then is dropped by
  FCM/APNs instead of arriving late (the server never sends one after the start either).
- The text is rendered on the server in the worker's language (the language of the worker's
  site, the same one the app's task titles use), with English as the fallback. Example: title
  `Feeding`, body `Starts at 07:00 · North farm`.
- On Android an unknown `channel_id` falls back to the app's default channel.
- **Badge:** to a token whose install opted in with `app_badge = true`, and only while the
  worker's count is at most 3 hours old, the message also carries the count:
  `aps.badge: <count>` and `android.notification.notification_count: <count>` (a count of 0 is
  sent as 0). Every other token gets exactly the message above, without those two fields.

### `task_withdrawn` (silent), to every live eForm token of the worker, opted in or not

```
data: {
  type: "task_withdrawn", v: "1",
  event_id: "<AreaRulePlanningId>", plan_day_key: "yyyy-MM-dd",
  planned_start_utc: "yyyy-MM-ddTHH:mm:ssZ",
  tag: "<tag>"                            // the same tag as the reminder it removes
}
android: { priority: high, ttl: (planned start + 24 h − now, minimum 1 s) }
apns: { headers: { apns-push-type: "background", apns-priority: "5",
                   apns-expiration: "<planned start + 24 h as epoch seconds>" },
        aps: { content-available: 1 } }
```

### What the app does

- On `task_withdrawn`, cancel the shown notification whose tag equals `data.tag`. Best effort
  on iOS: silent pushes are throttled and do not reach an app the user closed.
- Never cancel by event or day alone: a rescheduled task has a different tag. A notification the
  app shows itself (in the foreground) must use `data.tag` as its tag, so a later
  `task_withdrawn` can find it.
- An install that opted out may still receive a `task_withdrawn` for a reminder sent before;
  apps that do not know the type ignore it.

The service's report ("Payloads (final)") is the source of these shapes.

## Control reminders (`control_reminder`)

A rule on a control task can ask for a reminder on a later day (a follow-up). The web host plans it
as an outbox row of kind `control_reminder`; the service sends it through the same sender as
`task_due`.

- **Who:** every worker's token that opted in to task reminders (`task_reminders = true`).
- **Window:** from **07:00** on the reminder's day to **20:00**, in the property's local time (the
  same zone rule as above). The row's planned start is the 20:00 cutoff; the service never sends
  at or after it, and the transport expires there.
- **No withdraw:** a control reminder is never withdrawn (no `task_withdrawn` is sent for it).
- **No badge:** it carries no `aps.badge` / `notification_count`.
- **Tag:** `tag = control:<event_id>:<plan_day_key>:<planned start in UTC as yyyyMMdd'T'HHmm'Z'>`,
  for example `control:7:2026-11-23:20261123T1900Z` (at most 44 bytes). It is the Android
  notification tag, the APNs collapse id and the `tag` data field.

```
notification: { title: <from the rule>, body: <from the rule> }
data: {
  type: "control_reminder", v: "1",
  event_id: "<AreaRulePlanningId>", plan_day_key: "yyyy-MM-dd", property_id: "<PropertyId>",
  tag: "<tag>"
}
android: { priority: high, ttl: (planned start - now, minimum 1 s),
           notification: { channel_id: "tasks", tag: "<tag>" } }
apns: { headers: { apns-collapse-id: "<tag>", apns-expiration: "<planned start as epoch seconds>" },
        aps: { thread-id: "tasks" } }
```

- **Older apps:** apps that do not know a type ignore its data. Such an app shows the visible
  notification only when it is in the background.
- In the notification log it appears as a task reminder; the title tells it apart.

## Privacy

What leaves the server to Google and Apple: the task name, the local start time, the property
name, ids and the planned start. Never: worker names, e-mails, comments or field values. Server
logs carry ids and counts only.

## Evolution

Fields and `type` values are added, never changed or removed. A client ignores unknown fields and
unknown types.

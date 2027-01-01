# seed-scenario

Builds a complete, known scenario database **through the real API** (hosted in this process, like the integration tests), so every employee has one clear case and an expected result.

## Run

From the backend folder (`HrSystem/`):

```bash
dotnet run --project tools/seed-scenario -- --db hrtest_demo --ref-date 2027-01-01 --reset --data-dir "E:\hrwork\db" --out seed-hrtest_demo.json
```

| Option | Meaning |
|---|---|
| `--db` | Required. Must be `hrtest_*` (letters, digits, underscore). Anything else is refused. |
| `--server` | Default `(localdb)\MSSQLLocalDB`. Only LocalDB is accepted. |
| `--ref-date` | The reference date R (default: today). Every date is computed from it: M1..M3 are the three months before R's month. |
| `--reset` | Drop the database first. Without it, an already seeded database is left as is ("already seeded"). |
| `--data-dir` | Folder for new database files (or set `HR_TEST_DB_DIR`). |
| `--out` | The report: users and passwords, facts, direct writes. Every API call goes to `<out>.calls.log`. |

It uses the Testing environment: no Hangfire (the seeder runs the jobs itself on a moved clock), no emails, no push notifications, and in-memory file storage.

## What it builds

- One SuperAdmin (`superadmin@seed.test`).
- Company A `SEEDA` (PROFESSIONAL): 2 branches, 4 departments, job titles, morning and night shifts, public holidays, an OrganizationAdmin, an HR manager per branch, an HR specialist, 2 department managers and 12 employees, one case each (see `PeopleA()` in `Scenario.People.cs`).
- Company B `SEEDB` (BASIC): admin, HR manager, manager and 3 employees (for isolation checks).
- Sign-in states: an account that must change its password, a deactivated account, a company whose trial ended, a company whose subscription ended.
- A day-by-day replay from M1 to R: punches, HR manual attendance, requests of all 8 types in every state, the attendance job each morning, payroll for M1 and M2 (paid) and M3 (open), a loan, a resignation with its final settlement, documents, assets, goals, KPIs, reviews, invoices and notifications.

Same names, codes, amounts and passwords on every run (IDs differ). Passwords follow `Seed#<key>-2026` (admins and HR managers end with `x`).

## Direct database writes

Only where no endpoint exists, each listed in the report under `directDatabaseWrites`:

1. The `PLATFORM` organization and the SuperAdmin: no endpoint creates the first SuperAdmin.
2. `SEEDTRIAL`: `TrialEndDate` and `SubscriptionEndDate` moved to R-1. A trial only ends with time, and no endpoint changes it.

Timestamps the server takes from the wall clock rather than `IClock` (for example `GeneratedDate` on payslips) show when the seed ran, not the scenario date.

## A failing endpoint is a bug

If an API call fails, the run stops with `SEED FAILED` and the request and response. Log it and fix it with a test; do not work around it in the seeder.

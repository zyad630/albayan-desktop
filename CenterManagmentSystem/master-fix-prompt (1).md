# Master Fix Prompt: Offline-First Accounting/Enrollment System — Full Audit Findings

## Role & context

You are a senior .NET / EF Core engineer working on an **offline-first C# WPF + SQL Server system** for an educational center ("AL-Bayan"/CenterManagmentSystem). Architecture: WPF client, EF Core with a dual-context setup (`AppDbContext` → SQL Server when online; `LocalDbContext` / `AppDbContext.CreateSqliteContext()` → local SQLite cache/queue when offline), and a `SyncEngineService` that replays a local `SyncQueue` against the server when connectivity returns. MVVM with CommunityToolkit.Mvvm (`[RelayCommand]`, `[ObservableProperty]`).

This document consolidates **every issue found during a full manual code review** across `SyncEngineService.cs`, `AppDbContext.cs`, `LocalDbContext.cs`, `EnrollmentService.cs`, `PaymentService.cs`, `FinancialCalculator.cs`, `ConcurrencyService.cs`, `RefreshService.cs`, `AppDbContextFactory.cs`, the `Models` folder, and the `DailyCashViewModel` / `StudentProfileViewModel` / `InstallmentPaymentViewModel` screens.

Fix issues in the priority order below (P0 first). Make **targeted, minimal, well-reasoned changes** — do not rewrite files wholesale. Preserve all existing correct behavior: idempotent sync, RowVersion conflict detection, transactional integrity, Arabic user-facing messages, and activity/audit logging. After each fix, add a short code comment explaining what changed and why. At the end, produce a summary table: `Issue # | File | Method | Status`.

---

## P0 — Authorization bypasses (financial actions with no/broken server-side enforcement)

### P0-1. `PaymentService.VoidPaymentAsync` / `RestorePaymentAsync` — no permission check at all

**File:** `PaymentService.cs`

```csharp
public async Task<(bool Success, string Message)> VoidPaymentAsync(int paymentId, string reason)
{
    // Open for all users. Mandatory reason is required by the ViewModel for oversight.
    if (string.IsNullOrWhiteSpace(reason)) return (false, "يجب إدخال سبب الإلغاء.");
    ...
```
`RestorePaymentAsync` has **zero** permission check whatsoever (not even a `CurrentUser == null` check).

**Why this matters in practice:** the WPF UI is inconsistent about gating this — `StudentProfileViewModel` correctly uses `[RelayCommand(CanExecute = nameof(CanManagePayments))]`, but `DailyCashViewModel.DeleteTransaction` (used for the same underlying action from the Daily Cash screen) gates on `CanDeleteTransaction()`, which checks `CanAddExpense` — **not** `CanManagePayments` (see P0-2). Since the service itself enforces nothing, any caller path (a UI bug, a future API/automation surface, or a compromised client) can void or restore any payment.

**Required fix:** Add the standard permission check at the top of both `VoidPaymentAsync` and `RestorePaymentAsync`, matching the pattern used elsewhere in the same class (e.g. `ProcessPaymentAsync`):
```csharp
if (_globalState.CurrentUser == null || !_globalState.CurrentUser.CanManagePayments)
{
    if (_activityLogService != null)
        await _activityLogService.LogActionAsync("PermissionDenied", "Payment", paymentId.ToString(),
            $"محاولة غير مصرح بها لإلغاء/استعادة دفعة بواسطة: {_globalState.CurrentUser?.Username}");
    return (false, "هذا الإجراء غير مسموح لك حسب صلاحياتك.");
}
```
Also add the branch-isolation check (non-Admin users can only void/restore payments in their own branch), matching the pattern already used in `ProcessPaymentCoreAsync`.

### P0-2. `DailyCashViewModel.CanDeleteTransaction` uses the wrong permission flag

**File:** `DailyCashViewModel.cs`

```csharp
private bool CanDeleteTransaction(DailyTransaction? transaction)
{
    return !IsLoading && CanAddExpense && transaction != null;
}
```
This gates deleting/voiding a **system Payment record** (via `PaymentService.VoidPaymentAsync`, see the `else` branch in `DeleteTransaction`) using `CanAddExpense` (the expense-entry permission), while the equivalent action in `StudentProfileViewModel` correctly uses `CanManagePayments`.

**Required fix:** Split the CanExecute logic by transaction type, since this command handles two different underlying permissions:
```csharp
private bool CanDeleteTransaction(DailyTransaction? transaction)
{
    if (IsLoading || transaction == null) return false;
    return transaction.IsManual ? CanAddExpense : CanManagePayments;
}
```
Ensure `CanManagePayments` is exposed as a bindable property on `DailyCashViewModel` (add it if it doesn't already exist, following the same pattern as `CanAddExpense`).

### P0-3. `EnrollmentService.RescheduleInstallmentsAsync` — inverted/broken permission check

**File:** `EnrollmentService.cs`

```csharp
if (_globalState.CurrentUser == null || (!_globalState.CurrentUser.CanManageEnrollments && _globalState.CurrentUser.Role == UserRole.Manager))
{
     // Fallback: If not explicitly allowed and not admin/manager, check if they are at least logged in
     if (_globalState.CurrentUser == null) return (false, "يجب تسجيل الدخول أولاً.");
}
```
Any authenticated user — regardless of `CanManageEnrollments` — falls through and is allowed to reschedule the installment plan (change agreed price / installment counts), because the block only returns a failure when `CurrentUser == null`.

**Required fix:**
```csharp
if (_globalState.CurrentUser == null)
    return (false, "يجب تسجيل الدخول أولاً.");
if (!_globalState.CurrentUser.CanManageEnrollments)
    return (false, "هذا الإجراء غير مسموح لك حسب صلاحياتك.");
```
Also add the same `CanManageEnrollments` check to `RescheduleInstallmentsManualAsync`, which currently has **no permission check at all** (only checks `CurrentUser == null`).

---

## P1 — Data integrity / correctness risks

### P1-1. Triplicated installment-redistribution logic (drift risk between display and persisted state)

**Files:** `EnrollmentService.RedistributeInternal`, `PaymentService.RedistributeInternalAsync`, `FinancialCalculator.AllocateSequentially`

The same "allocate total paid sequentially across installments, mark IsPaid when `allocated >= baseline - 0.05m`" algorithm is implemented **three separate times**, with `EnrollmentService`/`PaymentService`'s versions additionally doing "baseline drift correction" (redistributing unpaid installment amounts when `TotalAgreedPrice` doesn't match the sum of installment baselines) that `FinancialCalculator.AllocateSequentially` does **not** do, since it's used purely for read-only display and doesn't mutate persisted installments.

**Risk:** if `TotalAgreedPrice` and the installment baseline sum ever drift (a scenario the code explicitly anticipates and logs a warning for — `"Baseline Drift detected..."`), the amount **displayed** via `FinancialCalculator` (e.g. in read-only summary screens) can differ from what's actually **persisted** on the installments (via `EnrollmentService`/`PaymentService`), because only the latter two apply drift correction.

**Required fix:** Extract the shared sequential-allocation core (Step 4 in both `RedistributeInternal` methods, and all of `AllocateSequentially`) into a single static method (e.g. in `FinancialCalculator` itself, or a new static `InstallmentAllocationEngine` class) that both `EnrollmentService` and `PaymentService` call after they've done their own baseline-drift correction/self-healing on the tracked `Installment` entities. `FinancialCalculator.CalculateEnrollment` should either (a) also apply the same drift-detection/correction rule before allocating (so a purely computed summary always matches what would be persisted), or (b) if kept simpler by design, add an explicit code comment stating that this method assumes `TotalAgreedPrice` and installment baselines are already reconciled, and is not a substitute for the persisted-state redistribution methods.

### P1-2. Fragile installment↔payment matching by position, not by identity — `SyncEngineService`

**File:** `SyncEngineService.cs` (`SyncEnrollmentAsync`, `SyncPaymentAsync`)

Installments are matched between local (SQLite) and server (SQL Server) copies using `OrderBy(i => i.DueDate).ThenBy(i => i.Id)` and then **positional index**. If two installments share the same `DueDate` (legitimately possible — e.g. a down payment and the first regular installment on the same day, or a manually rescheduled plan), the `Id` tie-break differs between local and server ids, so ordering can diverge and a payment can get attached to the wrong installment on sync.

**Required fix:** Add a stable `SequenceIndex` (int) property to `Installment`, set once at creation time (in `EnrollmentService.AddEnrollmentCoreAsync`, `RescheduleInstallmentsCoreAsync`, `RescheduleInstallmentsManualAsync`, and `PaymentService.CreateNewInstallmentAsync`), and include it in the `InstallmentSyncPayload` DTO and the enrollment payload built in `AppDbContext.SaveChangesAsync`. Use `OrderBy(i => i.SequenceIndex)` for all local↔server installment matching in `SyncEngineService` instead of `DueDate`/`Id`.

### P1-3. Redundant/misleading `!IsArchived` condition in enrollment duplicate check — `SyncEngineService`

**File:** `SyncEngineService.cs` (`SyncEnrollmentAsync`)

```csharp
var exists = await ctx.Enrollments.IgnoreQueryFilters()
    .AnyAsync(e => e.StudentId == studentId && e.CourseId == data.CourseId && !e.IsArchived, ct);
```
`AppDbContext` has a DB-level **unique index** on `(StudentId, CourseId)` with no `IsArchived` filter, and `EnrollmentService.AddEnrollmentCoreAsync`'s own `isAlreadyEnrolled` check (no `IgnoreQueryFilters`, no `IsArchived` condition) already prevents ever having two rows (archived or not) for the same student+course — re-enrollment is handled by `RestoreEnrollmentAsync` flipping `IsArchived` back to `false` on the same row. So `!e.IsArchived` here can never actually exclude anything; it's dead/misleading logic, not a functional bug.

**Required fix:** Simplify to `e.StudentId == studentId && e.CourseId == data.CourseId` (drop `!e.IsArchived`), and add a one-line comment in `AppDbContext.OnModelCreating` near the unique index referencing why archived enrollments don't need special-casing here (they can't coexist with a non-archived row for the same pair).

---

## P2 — Architecture, robustness & consistency

### P2-1. Magic number `3` (max sync retry threshold) duplicated across files

**Files:** `SyncEngineService.cs` (3 occurrences), `AppDbContext.cs` (1 occurrence)

**Required fix:** Introduce `public const int MaxSyncRetryCount = 3;` in a shared location (e.g. a new `SyncConstants` static class, or as a public const on `SyncEngineService`) and replace all 4 hardcoded occurrences.

### P2-2. WPF UI concerns embedded directly in `SyncEngineService`

**File:** `SyncEngineService.cs` (`ProcessSyncQueueAsync`, clock-skew detection block)

```csharp
System.Windows.Application.Current?.Dispatcher?.InvokeAsync(() => {
    var dialogService = _globalState.ServiceProvider?.GetService(typeof(IDialogService)) as IDialogService;
    dialogService?.ShowWarning(...);
});
```
Couples the sync engine to WPF, making it hard to test or reuse.

**Required fix:** Replace with `WeakReferenceMessenger.Default.Send(new ClockSkewDetectedMessage(diff))` (the messaging pattern already used elsewhere, e.g. `StudentChangedMessage`) and let the UI layer subscribe and show the dialog.

### P2-3. `DateTime.Now` vs `DateTime.UtcNow` inconsistency for persisted/compared timestamps

**Files:** `SyncEngineService.cs`, `AppDbContext.cs`, `LocalDbContext.cs` (`SyncIdMapping.MappedAt`, `CachedStudent/Course/Branch/User.LastSyncedAt`), `Payment.PaymentDate`/`VoidedAt`, `Enrollment.ArchivedDate`

Persisted timestamps used for sync ordering (`OrderBy(q => q.Timestamp)`), retention cutoffs (`MappedAt < cutoffDate`), and cross-device comparison all use local `DateTime.Now`, despite the app itself implementing clock-skew detection between devices (i.e., local time is explicitly acknowledged as unreliable for this purpose).

**Required fix:** Do a careful, mechanical pass — switch every `DateTime.Now` that is **persisted and later compared/ordered/expired** to `DateTime.UtcNow`. Leave `DateTime.Now` only where it's used to build a **user-facing display string** (e.g. `RestoreEnrollmentAsync`'s `$"[تمت الاستعادة: {DateTime.Now:yyyy/MM/dd}]"`). List every change made so it can be reviewed.

### P2-4. `AppDbContext.MirrorToLocalSqliteAsync` — silent, unsynchronized fire-and-forget

**File:** `AppDbContext.cs`

```csharp
_ = Task.Run(async () => await MirrorToLocalSqliteAsync(changes), CancellationToken.None);
```
On failure, only a `Log.Warning` is emitted — the local offline-read cache can silently drift from the server with no automatic recovery. There's also no protection against two concurrent calls racing on the same SQLite row.

**Required fix:**
1. On failure, set a flag (e.g. `IGlobalState.IsLocalCacheStale = true`) so the app can trigger `RefreshLocalCacheAsync()` opportunistically next time connectivity is confirmed.
2. Serialize `MirrorToLocalSqliteAsync` calls with a `SemaphoreSlim` (same pattern as `SyncEngineService._syncLock`).

### P2-5. `RefreshService` — no reentrancy guard on the async timer tick

**File:** `RefreshService.cs`

```csharp
_timer.Tick += async (s, e) => {
    if (_currentRefreshActionAsync != null)
        await _currentRefreshActionAsync();
};
```
If `refreshAction` takes longer than `intervalSeconds` (e.g. slow network), the `DispatcherTimer` can fire again before the previous invocation completes, causing overlapping concurrent executions of the same refresh logic.

**Required fix:** Add a re-entrancy guard:
```csharp
private bool _isRefreshing;
_timer.Tick += async (s, e) => {
    if (_isRefreshing || _currentRefreshActionAsync == null) return;
    _isRefreshing = true;
    try { await _currentRefreshActionAsync(); }
    finally { _isRefreshing = false; }
};
```

### P2-6. `AppDbContextFactory.cs` — hardcoded production server IP as silent fallback

**File:** `AppDbContextFactory.cs`

```csharp
catch
{
    connectionString = new SqlConnectionStringBuilder
    {
        DataSource = @"100.93.203.29,1433",
        ...
```
A real server address/port is embedded in source as a fallback if `ConfigService` fails to load, with no logging of which path was taken. This only affects EF Core design-time tooling (`dotnet ef migrations`), not the running app, but is a config-hygiene issue.

**Required fix:** Read the fallback connection string from an environment variable or a local (gitignored) `appsettings.Development.json` instead of hardcoding it in source, and log a warning when the fallback path is used so it's clear which connection string was actually applied during a migration.

---

## Verified as NOT a bug (no action needed, informational only)

- `AppDbContext.SaveChangesAsync`'s SQLite path **does** correctly wrap entity save + `SyncQueue` insertion in a single transaction (`Database.BeginTransactionAsync`) — atomicity is already handled correctly.
- `LocalDbContext.cs` and its backup copy are byte-for-byte identical — no configuration drift.
- The unique index on `Enrollment(StudentId, CourseId)` is intentional and consistent with the `RestoreEnrollmentAsync` re-enrollment flow (see P1-3 for the one related cleanup item).

---

## General instructions for all fixes

- Do not change public method signatures unless explicitly required above.
- Preserve all existing Arabic user-facing strings, logging calls, and activity/audit log entries; only change logic/permission checks/constants/timestamps as specified.
- Where a fix spans both `EnrollmentService`/`PaymentService` (server-authoritative logic) and a ViewModel (client-side `CanExecute` gating), fix the service layer first — the ViewModel-level check is a UX nicety, not a security boundary, and must never be the only enforcement.
- If any fix conflicts with business logic you're not fully certain about (e.g., whether Staff should have `CanManagePayments` by default), flag it explicitly instead of guessing silently.
- Finish with the summary table covering every issue number above (P0-1 through P2-6).

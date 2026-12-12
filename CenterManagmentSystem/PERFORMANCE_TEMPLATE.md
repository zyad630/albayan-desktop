# Performance Checklist / Optimization Template (WPF + EF Core)

> Goal: prevent UI freezes and slow scrolling with large datasets by design.

## 0) Golden rules

- Never `ToListAsync()` for thousands of rows without paging.
- Never heavy `.Include()` for list screens.
- Never load full entities when you only need 8 columns.
- Always do aggregates in SQL (`Sum/Count/GroupBy`) not in-memory.
- Always use cancellation for screen loads.
- For DataGrids, use virtualization + pixel scrolling.

---

## 1) Query Template (copy/paste)

### 1.1 Paged list (read-only)

```csharp
var query = _context.Enrollments
    .AsNoTracking()
    .Where(e => e.CourseId == courseId)
    .OrderBy(e => e.Id);

TotalItems = await query.CountAsync(ct);

var rows = await query
    .Skip(Skip)
    .Take(PageSize)
    .Select(e => new EnrollmentRowVm
    {
        Id = e.Id,
        StudentName = e.Student.Name,
        Paid = e.Payments.Where(p => !p.IsVoided).Sum(p => (decimal?)p.Amount) ?? 0m,
    })
    .ToListAsync(ct);
```

### 1.2 Search + paging

```csharp
var q = _context.Students
    .AsNoTracking()
    .Where(s => s.BranchId == branchId);

if (!string.IsNullOrWhiteSpace(SearchText))
{
    var term = SearchText.Trim();
    q = q.Where(s => s.Name.Contains(term) || s.Phone.Contains(term) || s.Code.Contains(term));
}

TotalItems = await q.CountAsync(ct);

var page = await q
    .OrderBy(s => s.Id)
    .Skip(Skip)
    .Take(PageSize)
    .Select(s => new StudentRowVm { Id = s.Id, Name = s.Name, Phone = s.Phone, Code = s.Code })
    .ToListAsync(ct);
```

### 1.3 For edit screens (tracked)

> IMPORTANT: do NOT use `AsNoTracking()` when you plan to edit and `SaveChangesAsync()`.

```csharp
var entity = await _context.Payments
    .IgnoreQueryFilters()
    .AsTracking()
    .FirstAsync(p => p.Id == paymentId, ct);

entity.Note = note;
await _context.SaveChangesAsync(ct);
```

---

## 2) ViewModel Template (Paged + Async + Cancel)

### 2.1 Base class

Use `PagedViewModel` (already added) for any screen with a grid.

### 2.2 Screen load pattern

```csharp
private CancellationTokenSource? _cts;

public async Task ReloadAsync()
{
    _cts?.Cancel();
    _cts = new CancellationTokenSource();
    var ct = _cts.Token;

    IsBusy = true;
    try
    {
        await LoadPageAsync(ct);
    }
    finally
    {
        IsBusy = false;
    }
}

private async Task LoadPageAsync(CancellationToken ct)
{
    // build query => CountAsync => Skip/Take => projection => ToListAsync
}
```

### 2.3 Paging commands

- Next: increment page then `ReloadAsync()`
- Prev: decrement page then `ReloadAsync()`
- PageSize changed: reset page then `ReloadAsync()`

---

## 3) EF Core: Global NoTracking (SAFE version)

### Why not force `NoTracking` globally?

Some services update entities like:
- `var user = await context.Users.FirstAsync(...);`
- modify fields
- `SaveChangesAsync()`

If tracking is globally disabled, this pattern stops working unless every update query uses `AsTracking()`.

### Recommendation (safe)

- Keep default tracking behavior.
- Enforce `AsNoTracking()` for ALL list/report queries.
- For updates, explicitly use `AsTracking()` (shown above).

If you still want global NoTracking, do it ONLY if we first audit update paths and add `AsTracking()` where needed.

---

## 4) Index checklist (SQL Server)

> You already have many indexes in `OnModelCreating`. Add only if you see slow query plans.

Common ones:

```sql
CREATE INDEX IX_Enrollment_CourseId_Id ON Enrollments(CourseId, Id);
CREATE INDEX IX_Student_NormalizedName ON Students(NormalizedName);
CREATE INDEX IX_Payment_EnrollmentId_IsVoided ON Payments(EnrollmentId, IsVoided);
```

---

## 5) Cache template (for expensive stats)

> Use only for computed stats, never for money records.

```csharp
return await _cache.GetOrCreateAsync($"stats_{courseId}", async entry =>
{
    entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(15);

    return await _context.Enrollments
        .AsNoTracking()
        .Where(e => e.CourseId == courseId)
        .GroupBy(_ => 1)
        .Select(g => new CourseStats
        {
            Count = g.Count(),
            Total = g.Sum(x => x.TotalAgreedPrice)
        })
        .FirstAsync(ct);
});
```

---

## 6) WPF DataGrid checklist

- `VirtualizingPanel.IsVirtualizing="True"`
- `VirtualizingPanel.VirtualizationMode="Recycling"`
- `ScrollViewer.CanContentScroll="True"`
- `ScrollViewer.IsDeferredScrollingEnabled="True"`
- `ScrollViewer.ScrollChanged` handlers: avoid heavy logic
- Prefer `TextColumn` bindings over complex templates for large grids

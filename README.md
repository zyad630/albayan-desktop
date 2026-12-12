# Al-Bayan — Training Center Management System (Desktop)

Desktop system for a licensed training center: students, diplomas and courses, payments and receipts, reports, and WhatsApp notifications to students.

**Stack:** C# · .NET 8 · WPF (MVVM, CommunityToolkit.Mvvm) · Entity Framework Core (SQLite / SQL Server) · BCrypt · ClosedXML / OpenXML (Excel & Word export) · Serilog · Velopack (auto-updates) · Node.js WhatsApp server

## Solution layout
| Project | Purpose |
|---|---|
| `CenterManagmentSystem/` | Main WPF application |
| `CenterManagmentSystem.Tests/` | Unit tests |
| `CenterManagmentSystem.VendorTool*/` | Internal licensing / vendor tools |
| `WhatsAppServer/` | Node.js service that sends WhatsApp notifications |

## Build
```bash
dotnet build CenterManagmentSystem.sln
```

> Private repository — client project. Databases, backups, receipts and build outputs are excluded via `.gitignore`.

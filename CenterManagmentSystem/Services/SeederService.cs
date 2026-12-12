using CenterManagmentSystem.Data;
using CenterManagmentSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace CenterManagmentSystem.Services;

public interface ISeederService
{
    Task SeedAsync();
    Task WipeFakeStudentsAsync();
}

public class SeederService : ISeederService
{
    private readonly AppDbContext _context;
    private readonly IGlobalState _globalState;

    public SeederService(AppDbContext context, IGlobalState globalState)
    {
        _context = context;
        _globalState = globalState;
    }

    public async Task SeedAsync()
    {
        // 0. Ensure Required Branches Exist
        var branchesToSeed = new List<(string Name, string Code)>
        {
            ("فرع أسيوط", "ASSIUT"),
            ("فرع سوهاج", "SOHAG")
        };

        foreach (var b in branchesToSeed)
        {
            var existing = await _context.Branches.IgnoreQueryFilters()
                .FirstOrDefaultAsync(br => br.Code == b.Code || br.Name == b.Name);
                
            if (existing == null)
            {
                // Fallback: If there's a generic "MAIN" branch, rename it to Assiut instead of creating a new one
                if (b.Code == "ASSIUT")
                {
                    var main = await _context.Branches.IgnoreQueryFilters()
                        .FirstOrDefaultAsync(br => br.Code == "MAIN");
                    if (main != null)
                    {
                        main.Name = b.Name;
                        main.Code = b.Code;
                        _context.Branches.Update(main);
                        continue;
                    }
                }
                
                _context.Branches.Add(new Branch { Name = b.Name, Code = b.Code });
            }
            else
            {
                // Ensure name/code match even if they exist
                if (existing.Name != b.Name || existing.Code != b.Code)
                {
                    existing.Name = b.Name;
                    existing.Code = b.Code;
                    _context.Branches.Update(existing);
                }
            }
        }
        await _context.SaveChangesAsync();

        // Get Main Branch for further seeding
        var mainBranch = await _context.Branches.IgnoreQueryFilters().FirstOrDefaultAsync(b => b.Code == "ASSIUT")
                         ?? await _context.Branches.IgnoreQueryFilters().FirstOrDefaultAsync();

        // 1. Seed Courses ONLY IF EMPTY
        if (!await _context.Courses.AnyAsync())
        {
            var requiredCourses = new List<Course>
            {
                // Health Services
                new Course { Name = "مساعد خدمات صحيه تمهيدي", Category = "الخدمات الصحية", Level = "تأهيل", DefaultPrice = 1500, Description = "مساعد خدمات صحية - تأهيل" },
                new Course { Name = "مساعد خدمات صحيه نهائي", Category = "الخدمات الصحية", Level = "استكمال", DefaultPrice = 1500, Description = "مساعد خدمات صحية - استكمال" },
                
                // Computer
                new Course { Name = "حاسب الي تمهيدي", Category = "تكنولوجيا المعلومات", Level = "تأهيل", DefaultPrice = 800 },
                new Course { Name = "حاسب الي نهائي", Category = "تكنولوجيا المعلومات", Level = "استكمال", DefaultPrice = 1000 },
                
                // English
                new Course { Name = "انجليزي تأسيس", Category = "اللغات", Level = "تأهيل", DefaultPrice = 600 },
                new Course { Name = "انجليزي متقدم", Category = "اللغات", Level = "استكمال", DefaultPrice = 800 },
                
                // Surveying & Maps
                new Course { Name = "مساحه وخرائط تمهيدي", Category = "المساحة والخرائط", Level = "تأهيل", DefaultPrice = 1200 },
                new Course { Name = "مساحه وخرائط نهائي", Category = "المساحة والخرائط", Level = "استكمال", DefaultPrice = 1500 },
                
                // others
                new Course { Name = "اسعافات اوليه", Category = "أخرى", Level = "دورة", DefaultPrice = 400, Type = CourseType.Training },
                new Course { Name = "صيانه محمول", Category = "تكنولوجيا المعلومات", Level = "دورة", DefaultPrice = 1000 }
            };

            foreach (var course in requiredCourses)
            {
                course.BranchId = mainBranch?.Id ?? 1;
                _context.Courses.Add(course);
            }
            await _context.SaveChangesAsync();
        }

        // 2. Printing Config
        var config = await _context.PrintingConfigs.IgnoreQueryFilters().FirstOrDefaultAsync();
        if (config == null)
        {
            config = new PrintingConfig
            {
                BranchId = mainBranch?.Id ?? 1,
                HeaderText = "مركز البيان للتدريب",
                FooterText = "شكراً لثقتكم بنا - مركز البيان",
                PrimaryColor = "#2C3E50",
                Template = "Modern"
            };
            _context.PrintingConfigs.Add(config);
        }
        await _context.SaveChangesAsync();

        // 3. Status/Wipe Logic handled below...
        // We only keep Courses and Branch seeding as they are system requirements.

        // 3. Seed Message Templates
        // 3. Seed Message Templates (Upsert Logic to force update)
        // 3. Seed Message Templates (Upsert Logic to force update)
        // 3. Seed Message Templates (Upsert Logic to force update)
        var templates = new List<MessageTemplate>
        {
            // 1. Payment Due Today
            new MessageTemplate { 
                Name = "payment_due", 
                Alias = "قسط مستحق (اليوم)", 
                Category = "Payment",
                Content = "أ/ {0} 🌸\nنود تذكيركم بأن قسط دورة {1}\nبقيمة {2} جنيه\nمستحق اليوم {3}.\n\nبرجاء التكرم بالسداد في أقرب وقت.\nشاكرين تعاونكم 🤍\nمركز البيان للتدريب"
            },
            // 2. Payment Overdue
            new MessageTemplate { 
                Name = "payment_overdue", 
                Alias = "قسط متأخر", 
                Category = "Payment",
                Content = "أ/ {0}\nنحيط سيادتكم علمًا بأن قسط دورة {1}\nبقيمة {2} جنيه\nمتأخر منذ {3}.\n\nيرجى السداد في أقرب وقت ممكن\nلتجنب إيقاف الحضور أو الخدمة.\n\nمركز البيان للتدريب"
            },
            // 3. Payment Upcoming
            new MessageTemplate { 
                Name = "payment_upcoming", 
                Alias = "تذكير قسط (قبل الموعد)", 
                Category = "Payment",
                Content = "أ/ {0} 🌷\nنود تذكيركم بقرب موعد سداد\nقسط دورة {1}\nبقيمة {2} جنيه\nوذلك بتاريخ {3}.\n\nنرجو الاستعداد للسداد.\nمركز البيان للتدريب"
            },
            // NEW: Severe Overdue
            new MessageTemplate { 
                Name = "payment_severe", 
                Alias = "إنذار نهائي (تأخير شديد)", 
                Category = "Payment",
                Content = "إنذار نهائي ⚠️\nأ/ {0}\nنحيطكم علماً بتأخر سداد قسط دورة {1}\nبقيمة {2} جنيه\nلفترة تتجاوز 14 يوماً.\n\nيرجى السداد فوراً لتجنب 'الفصل النهائي'\nوإلغاء قيدكم بالدورة.\n\nإدارة مركز البيان"
            },
            // 4. Registration Confirmed
            new MessageTemplate { 
                Name = "registration_confirmed", 
                Alias = "تأكيد حجز", 
                Category = "Registration",
                Content = "تم تأكيد تسجيلكم بنجاح ✅\n\nالاسم: {0}\nالدورة: {1}\nتاريخ البدء: {3}\n\nنتمنى لكم تجربة تعليمية مميزة 🌟\nمركز البيان للتدريب"
                // Note: Using {3} for Date here to match our convention
            },
            // 5. Emergency Alert
            new MessageTemplate { 
                Name = "emergency_alert", 
                Alias = "تنبيه هام/طارئ", 
                Category = "Urgent",
                Content = "تنبيه هام 🚨\nأ/ {0}\n\nيرجى التوجه إلى مركز البيان\nفي أقرب وقت ممكن\nلأمر هام متعلق بدورة {1}.\n\nيرجى عدم التأخير.\nإدارة مركز البيان"
            },
            // 6. Absence Warning
            new MessageTemplate { 
                Name = "absence_warning", 
                Alias = "غياب متدرب", 
                Category = "Attendance",
                Content = "أ/ {0}\nنلاحظ غيابكم عن محاضرة\nدورة {1} اليوم.\n\nيرجى التواصل مع الإدارة\nلمعرفة التفاصيل.\n\nمركز البيان للتدريب"
            },
            // 7. General Announcement
            new MessageTemplate { 
                Name = "general_announcement", 
                Alias = "رسالة عامة", 
                Category = "General",
                Content = "تنويه هام 📢\nعلى جميع متدربي دورة {1}\nالالتزام بمواعيد الحضور\nوإحضار الأدوات المطلوبة.\n\nمع تمنياتنا بالتوفيق\nمركز البيان للتدريب"
            }
        };

        foreach (var t in templates)
        {
            var existing = await _context.MessageTemplates.FirstOrDefaultAsync(mt => mt.Name == t.Name);
            if (existing != null)
            {
                // Verify content and update if needed (or force update)
                existing.Content = t.Content;
                existing.Alias = t.Alias;
                existing.Category = t.Category;
                _context.MessageTemplates.Update(existing);
            }
            else
            {
                _context.MessageTemplates.Add(t);
            }
        }
        await _context.SaveChangesAsync();
    }

    public async Task WipeFakeStudentsAsync()
    {
        // Internal maintenance function - role check is usually handled by the caller/UI
        // but it's safe to keep data integrity by using transaction.

        // 1. Transactional/Audit Records (No logical dependencies on each other)
        var auditLogs = await _context.AuditLogs.IgnoreQueryFilters().ToListAsync();
        if (auditLogs.Any()) _context.AuditLogs.RemoveRange(auditLogs);

        var activityLogs = await _context.ActivityLogs.IgnoreQueryFilters().ToListAsync();
        if (activityLogs.Any()) _context.ActivityLogs.RemoveRange(activityLogs);

        var payments = await _context.Payments.IgnoreQueryFilters().ToListAsync();
        if (payments.Any()) _context.Payments.RemoveRange(payments);

        var expenses = await _context.Expenses.IgnoreQueryFilters().ToListAsync();
        if (expenses.Any()) _context.Expenses.RemoveRange(expenses);

        // 2. Structural Dependencies (Installments depend on Enrollments, Enrollments on Students)
        // We delete in reverse order of dependency if Cascade is not used, 
        // but given our AppDbContext setup, deleting students with Cascade enabled
        // is more efficient. However, to be 100% sure and avoid "severed association" errors:
        
        var installments = await _context.Installments.IgnoreQueryFilters().ToListAsync();
        if (installments.Any()) _context.Installments.RemoveRange(installments);

        var enrollments = await _context.Enrollments.IgnoreQueryFilters().ToListAsync();
        if (enrollments.Any()) _context.Enrollments.RemoveRange(enrollments);

        var students = await _context.Students.IgnoreQueryFilters().ToListAsync();
        if (students.Any()) _context.Students.RemoveRange(students);

        await _context.SaveChangesAsync();
    }
}


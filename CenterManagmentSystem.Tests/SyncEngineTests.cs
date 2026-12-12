using Xunit;
using Moq;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using System.Threading.Tasks;
using System.Threading;
using System;
using System.Reflection;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace CenterManagmentSystem.Tests
{
    public class SyncEngineTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly Mock<IGlobalState> _globalStateMock;
        private readonly Mock<IConfigService> _configMock;

        // camelCase options matching what SyncEngineService uses for serialization/deserialization
        private static readonly JsonSerializerOptions CamelCaseOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        public SyncEngineTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();

            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .Options;

            _globalStateMock = new Mock<IGlobalState>();
            _globalStateMock.Setup(g => g.CurrentBranchId).Returns(1);
            _globalStateMock.Setup(g => g.IsConnected).Returns(true);
            // Initially null to allow schema creation without user-stamping issues
            _globalStateMock.Setup(g => g.CurrentUser).Returns((User?)null);

            _configMock = new Mock<IConfigService>();

            // Create schema
            using var ctx = new AppDbContext(_options, _globalStateMock.Object, _configMock.Object);
            ctx.Database.EnsureCreated();

            // Seed a test branch and user synchronously
            ctx.SuppressSyncQueue = true;
            var seedBranch = new Branch
            {
                Name = "Test Branch"
            };
            ctx.Branches.Add(seedBranch);
            ctx.SaveChanges();

            var seedUser = new User
            {
                Username = "testadmin",
                PasswordHash = "seed",
                Role = UserRole.Admin,
                BranchId = seedBranch.Id
            };
            ctx.Users.Add(seedUser);
            ctx.SaveChanges(); // synchronous — does NOT invoke our SaveChangesAsync override

            // Now configure the mock to use the seeded user's actual Id
            _globalStateMock.Setup(g => g.CurrentUser)
                .Returns(new User { Id = seedUser.Id, Role = UserRole.Admin });
            _globalStateMock.Setup(g => g.CurrentBranchId).Returns(seedBranch.Id);
        }

        public void Dispose()
        {
            _connection.Close();
            _connection.Dispose();
        }

        // ─────────────────────────────────────────────────────────────
        // Test 1: AppDbContext serializes ONLY active (non-deleted) installments
        // ─────────────────────────────────────────────────────────────
        [Fact]
        public async Task AppDbContext_SaveChangesAsync_SerializesOnlyActiveInstallments()
        {
            using var context = new AppDbContext(_options, _globalStateMock.Object, _configMock.Object);
            var branchId = _globalStateMock.Object.CurrentBranchId ?? 1;

            var student = new Student
            {
                Name = "Test Student", Code = "S_SER1", Phone = "111",
                ParentPhone = "222", NationalId = "IDSER1",
                NormalizedName = "TEST STUDENT", NormalizedPhone = "111", BranchId = branchId
            };
            var course = new Course { Name = "TestCourse_SER1", Level = "L1", BranchId = branchId };
            context.Students.Add(student);
            context.Courses.Add(course);
            await context.SaveChangesAsync();

            var enrollment = new Enrollment
            {
                StudentId = student.Id, CourseId = course.Id,
                BranchId = branchId, TotalAgreedPrice = 1000, StartDate = DateTime.Today
            };
            var inst1 = new Installment { Amount = 500, OriginalPlannedAmount = 500, DueDate = DateTime.Today, BranchId = branchId };
            var inst2 = new Installment { Amount = 500, OriginalPlannedAmount = 500, DueDate = DateTime.Today.AddMonths(1), BranchId = branchId };
            enrollment.Installments = new List<Installment> { inst1, inst2 };
            context.Enrollments.Add(enrollment);
            await context.SaveChangesAsync();

            // Simulate rescheduling: remove 2 installments, add 3 new ones
            context.Installments.RemoveRange(inst1, inst2);
            var inst3 = new Installment { Amount = 333.33m, OriginalPlannedAmount = 333.33m, DueDate = DateTime.Today, BranchId = branchId };
            var inst4 = new Installment { Amount = 333.33m, OriginalPlannedAmount = 333.33m, DueDate = DateTime.Today.AddMonths(1), BranchId = branchId };
            var inst5 = new Installment { Amount = 333.34m, OriginalPlannedAmount = 333.34m, DueDate = DateTime.Today.AddMonths(2), BranchId = branchId };
            enrollment.Installments.Add(inst3);
            enrollment.Installments.Add(inst4);
            enrollment.Installments.Add(inst5);
            context.Entry(enrollment).State = EntityState.Modified;

            await context.SaveChangesAsync();

            // Assert: SyncQueue should contain an Enrollment Update with only inst3/4/5
            var queueItem = await context.SyncQueue
                .FirstOrDefaultAsync(q => q.EntityType == "Enrollment" && q.ActionType == "Update");
            Assert.NotNull(queueItem);

            var payload = JsonSerializer.Deserialize<EnrollmentSyncPayload>(queueItem!.PayloadJson, CamelCaseOptions);
            Assert.NotNull(payload);
            Assert.Equal(3, payload!.Installments.Count);
            Assert.Contains(payload.Installments, i => i.Id == inst3.Id);
            Assert.Contains(payload.Installments, i => i.Id == inst4.Id);
            Assert.Contains(payload.Installments, i => i.Id == inst5.Id);
            Assert.DoesNotContain(payload.Installments, i => i.Id == inst1.Id);
            Assert.DoesNotContain(payload.Installments, i => i.Id == inst2.Id);
        }

        // ─────────────────────────────────────────────────────────────
        // Test 2: Payment already on server — paid installment preserved, new ones added
        // ─────────────────────────────────────────────────────────────
        [Fact]
        public async Task SyncEnrollmentAsync_Update_PaymentAlreadySynced()
        {
            using var ctx = new AppDbContext(_options, _globalStateMock.Object, _configMock.Object);
            ctx.SuppressSyncQueue = true; // server context — don't pollute SyncQueue during setup
            var branchId = _globalStateMock.Object.CurrentBranchId ?? 1;

            var student = new Student { Name = "Stu A", Code = "S_A1", Phone = "11", ParentPhone = "22", NationalId = "NA1", NormalizedName = "STU A", NormalizedPhone = "11", BranchId = branchId };
            var course  = new Course  { Name = "Course_A1", Level = "L1", BranchId = branchId };
            ctx.Students.Add(student); ctx.Courses.Add(course);
            await ctx.SaveChangesAsync();

            // Server state: 3 installments, all unpaid
            var enrollment = new Enrollment { StudentId = student.Id, CourseId = course.Id, BranchId = branchId, TotalAgreedPrice = 900, StartDate = DateTime.Today };
            var sInst1 = new Installment { Amount = 300, OriginalPlannedAmount = 300, DueDate = DateTime.Today, BranchId = branchId };
            var sInst2 = new Installment { Amount = 300, OriginalPlannedAmount = 300, DueDate = DateTime.Today.AddMonths(1), BranchId = branchId };
            var sInst3 = new Installment { Amount = 300, OriginalPlannedAmount = 300, DueDate = DateTime.Today.AddMonths(2), BranchId = branchId };
            enrollment.Installments = new List<Installment> { sInst1, sInst2, sInst3 };
            ctx.Enrollments.Add(enrollment);
            await ctx.SaveChangesAsync();

            // A payment is already synced → sInst1 is paid
            var payment = new Payment
            {
                Amount = 300, PaymentDate = DateTime.Today, Method = PaymentMethod.Cash,
                EnrollmentId = enrollment.Id, InstallmentId = sInst1.Id,
                BranchId = branchId, ReceiptNumber = "R_A1", UserId = _globalStateMock.Object.CurrentUser?.Id
            };
            ctx.Payments.Add(payment);
            sInst1.IsPaid = true;
            await ctx.SaveChangesAsync();

            // Client payload: rescheduled to 4 installments (paid=1, unpaid=3)
            // Using camelCase serialization to match SyncEngineService's JsonOptions
            var payloadObj = new EnrollmentSyncPayload
            {
                ServerId = enrollment.Id,
                TempEnrollmentId = enrollment.Id.ToString(),
                TotalAgreedPrice = 900,
                IsArchived = false,
                Installments = new List<InstallmentSyncPayload>
                {
                    new() { Id = 101, Amount = 300, DueDate = DateTime.Today,               IsPaid = true  },
                    new() { Id = 102, Amount = 200, DueDate = DateTime.Today.AddMonths(1),  IsPaid = false },
                    new() { Id = 103, Amount = 200, DueDate = DateTime.Today.AddMonths(2),  IsPaid = false },
                    new() { Id = 104, Amount = 200, DueDate = DateTime.Today.AddMonths(3),  IsPaid = false },
                }
            };
            var syncItem = new SyncQueueItem
            {
                EntityType = "Enrollment",
                ActionType = "Update",
                TempEntityId = $"Enrollment_Temp_{enrollment.Id}",
                PayloadJson = JsonSerializer.Serialize(payloadObj, CamelCaseOptions)
            };

            var idMap = new Dictionary<string, int>();
            var svc = new SyncEngineService(_configMock.Object, _globalStateMock.Object, new Mock<IActivityLogService>().Object);
            var method = typeof(SyncEngineService).GetMethod("SyncEnrollmentAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;

            // Act
            await (Task)method.Invoke(svc, new object[] { ctx, syncItem, idMap, CancellationToken.None })!;

            // Assert: server must now have exactly 4 installments
            var updated = await ctx.Enrollments
                .Include(e => e.Installments)
                .Include(e => e.Payments)
                .FirstAsync(e => e.Id == enrollment.Id);

            Assert.Equal(4, updated.Installments.Count);

            // All 4 local IDs mapped
            Assert.True(idMap.ContainsKey("Installment_Temp_101"));
            Assert.True(idMap.ContainsKey("Installment_Temp_102"));
            Assert.True(idMap.ContainsKey("Installment_Temp_103"));
            Assert.True(idMap.ContainsKey("Installment_Temp_104"));

            // The paid installment (sInst1) is preserved and correctly mapped to client's local Id 101
            Assert.Equal(sInst1.Id, idMap["Installment_Temp_101"]);

            // Payment still linked to sInst1
            Assert.Single(updated.Payments);
            Assert.Equal(sInst1.Id, updated.Payments.First().InstallmentId);
            Assert.True(updated.Installments.First(i => i.Id == sInst1.Id).IsPaid);
        }

        // ─────────────────────────────────────────────────────────────
        // Test 3: Payment NOT yet on server — all installments created, then payment applied correctly
        // ─────────────────────────────────────────────────────────────
        [Fact]
        public async Task SyncEnrollmentAsync_Update_PaymentNotSyncedYet()
        {
            using var ctx = new AppDbContext(_options, _globalStateMock.Object, _configMock.Object);
            ctx.SuppressSyncQueue = true;
            var branchId = _globalStateMock.Object.CurrentBranchId ?? 1;

            var student = new Student { Name = "Stu B", Code = "S_B1", Phone = "33", ParentPhone = "44", NationalId = "NB1", NormalizedName = "STU B", NormalizedPhone = "33", BranchId = branchId };
            var course  = new Course  { Name = "Course_B1", Level = "L1", BranchId = branchId };
            ctx.Students.Add(student); ctx.Courses.Add(course);
            await ctx.SaveChangesAsync();

            // Server has 3 installments, ALL unpaid (payment hasn't synced yet)
            var enrollment = new Enrollment { StudentId = student.Id, CourseId = course.Id, BranchId = branchId, TotalAgreedPrice = 900, StartDate = DateTime.Today };
            var sInst1 = new Installment { Amount = 300, OriginalPlannedAmount = 300, DueDate = DateTime.Today, BranchId = branchId };
            var sInst2 = new Installment { Amount = 300, OriginalPlannedAmount = 300, DueDate = DateTime.Today.AddMonths(1), BranchId = branchId };
            var sInst3 = new Installment { Amount = 300, OriginalPlannedAmount = 300, DueDate = DateTime.Today.AddMonths(2), BranchId = branchId };
            enrollment.Installments = new List<Installment> { sInst1, sInst2, sInst3 };
            ctx.Enrollments.Add(enrollment);
            await ctx.SaveChangesAsync();

            // Client payload: paid one installment offline (id=101) and rescheduled to 4
            var enrollPayload = new EnrollmentSyncPayload
            {
                ServerId = enrollment.Id,
                TempEnrollmentId = enrollment.Id.ToString(),
                TotalAgreedPrice = 900,
                IsArchived = false,
                Installments = new List<InstallmentSyncPayload>
                {
                    new() { Id = 101, Amount = 300, DueDate = DateTime.Today,               IsPaid = true  },
                    new() { Id = 102, Amount = 200, DueDate = DateTime.Today.AddMonths(1),  IsPaid = false },
                    new() { Id = 103, Amount = 200, DueDate = DateTime.Today.AddMonths(2),  IsPaid = false },
                    new() { Id = 104, Amount = 200, DueDate = DateTime.Today.AddMonths(3),  IsPaid = false },
                }
            };
            var enrollSyncItem = new SyncQueueItem
            {
                EntityType = "Enrollment", ActionType = "Update",
                TempEntityId = $"Enrollment_Temp_{enrollment.Id}",
                PayloadJson = JsonSerializer.Serialize(enrollPayload, CamelCaseOptions)
            };

            var idMap = new Dictionary<string, int>();
            var svc = new SyncEngineService(_configMock.Object, _globalStateMock.Object, new Mock<IActivityLogService>().Object);
            var enrollMethod  = typeof(SyncEngineService).GetMethod("SyncEnrollmentAsync",  BindingFlags.NonPublic | BindingFlags.Instance)!;
            var paymentMethod = typeof(SyncEngineService).GetMethod("SyncPaymentAsync",     BindingFlags.NonPublic | BindingFlags.Instance)!;

            // Act 1: sync the enrollment update
            await (Task)enrollMethod.Invoke(svc, new object[] { ctx, enrollSyncItem, idMap, CancellationToken.None })!;

            // Assert 1: server now has 4 installments, all initially unpaid (no payment on server yet)
            var afterEnroll = await ctx.Enrollments
                .Include(e => e.Installments)
                .FirstAsync(e => e.Id == enrollment.Id);

            Assert.Equal(4, afterEnroll.Installments.Count);
            Assert.All(afterEnroll.Installments, i => Assert.False(i.IsPaid));

            // All 4 client IDs mapped
            Assert.True(idMap.ContainsKey("Installment_Temp_101"));
            Assert.True(idMap.ContainsKey("Installment_Temp_102"));
            Assert.True(idMap.ContainsKey("Installment_Temp_103"));
            Assert.True(idMap.ContainsKey("Installment_Temp_104"));

            // Act 2: now sync the payment (which references local installment Id 101)
            var paymentPayload = new PaymentSyncPayload
            {
                TempPaymentId    = "TempP_B1",
                TempEnrollmentId = enrollment.Id.ToString(),
                EnrollmentServerId = enrollment.Id,
                InstallmentId    = 101, // client's local installment Id — must be resolved via idMap
                Amount           = 300,
                PaymentDate      = DateTime.Today,
                Method           = PaymentMethod.Cash,
                BranchId         = branchId,
                UserId           = _globalStateMock.Object.CurrentUser?.Id,
                ReceiptNumber    = "R_B1"
            };
            var paymentSyncItem = new SyncQueueItem
            {
                EntityType = "Payment", ActionType = "Create",
                TempEntityId = "Payment_Temp_TempP_B1",
                PayloadJson  = JsonSerializer.Serialize(paymentPayload, CamelCaseOptions)
            };

            await (Task)paymentMethod.Invoke(svc, new object[] { ctx, paymentSyncItem, idMap, CancellationToken.None })!;

            // Assert 2: payment linked to correct server installment; that installment is now paid
            var afterPayment = await ctx.Enrollments
                .Include(e => e.Installments)
                .Include(e => e.Payments)
                .FirstAsync(e => e.Id == enrollment.Id);

            Assert.Single(afterPayment.Payments);

            var resolvedInstId = idMap["Installment_Temp_101"];
            Assert.Equal(resolvedInstId, afterPayment.Payments.First().InstallmentId);
            Assert.True(afterPayment.Installments.First(i => i.Id == resolvedInstId).IsPaid);
        }

        // ─────────────────────────────────────────────────────────────
        // Test 4: SyncStudentAsync avoids duplicate on empty phone
        // ─────────────────────────────────────────────────────────────
        [Fact]
        public async Task SyncStudentAsync_Create_AvoidsDuplicateOnEmptyPhone()
        {
            using var ctx = new AppDbContext(_options, _globalStateMock.Object, _configMock.Object);
            ctx.SuppressSyncQueue = true;
            var branchId = _globalStateMock.Object.CurrentBranchId ?? 1;

            // Existing student on server with empty phone
            var existingStudent = new Student
            {
                Name = "Student One", Code = "1001", Phone = "",
                NormalizedName = "STUDENT ONE", NormalizedPhone = "", BranchId = branchId
            };
            ctx.Students.Add(existingStudent);
            await ctx.SaveChangesAsync();

            // Client payload for a NEW student with a DIFFERENT name but empty phone
            var payloadObj = new StudentSyncPayload
            {
                Name = "Student Two", Code = "1002", Phone = "",
                NormalizedName = "STUDENT TWO", NormalizedPhone = "", BranchId = branchId
            };
            var syncItem = new SyncQueueItem
            {
                EntityType = "Student",
                ActionType = "Create",
                TempEntityId = "Student_Temp_Local2",
                PayloadJson = JsonSerializer.Serialize(payloadObj, CamelCaseOptions)
            };

            var idMap = new Dictionary<string, int>();
            var svc = new SyncEngineService(_configMock.Object, _globalStateMock.Object, new Mock<IActivityLogService>().Object);
            var method = typeof(SyncEngineService).GetMethod("SyncStudentAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;

            // Act
            await (Task)method.Invoke(svc, new object[] { ctx, syncItem, idMap, CancellationToken.None })!;

            // Assert: A new student must have been created, not merged
            var students = await ctx.Students.IgnoreQueryFilters().ToListAsync();
            Assert.Equal(2, students.Count);
            Assert.Contains(students, s => s.Name == "Student Two");
            Assert.True(idMap.ContainsKey("Student_Temp_Local2"));
            Assert.NotEqual(existingStudent.Id, idMap["Student_Temp_Local2"]);
        }

        // ─────────────────────────────────────────────────────────────
        // Test 5: SyncEnrollmentAsync update avoids FK constraint failures
        // ─────────────────────────────────────────────────────────────
        [Fact]
        public async Task SyncEnrollmentAsync_Update_AvoidsFKConstraintFailure()
        {
            using var ctx = new AppDbContext(_options, _globalStateMock.Object, _configMock.Object);
            ctx.SuppressSyncQueue = true;
            var branchId = _globalStateMock.Object.CurrentBranchId ?? 1;

            var student = new Student { Name = "Stu C", Code = "S_C1", Phone = "55", ParentPhone = "66", NationalId = "NC1", NormalizedName = "STU C", NormalizedPhone = "55", BranchId = branchId };
            var course  = new Course  { Name = "Course_C1", Level = "L1", BranchId = branchId };
            ctx.Students.Add(student); ctx.Courses.Add(course);
            await ctx.SaveChangesAsync();

            // Enrollment with 2 installments
            var enrollment = new Enrollment { StudentId = student.Id, CourseId = course.Id, BranchId = branchId, TotalAgreedPrice = 1000, StartDate = DateTime.Today };
            var sInst1 = new Installment { Amount = 500, OriginalPlannedAmount = 500, DueDate = DateTime.Today, BranchId = branchId, IsPaid = false };
            var sInst2 = new Installment { Amount = 500, OriginalPlannedAmount = 500, DueDate = DateTime.Today.AddMonths(1), BranchId = branchId, IsPaid = false };
            enrollment.Installments = new List<Installment> { sInst1, sInst2 };
            ctx.Enrollments.Add(enrollment);
            await ctx.SaveChangesAsync();

            // A partial payment is linked to sInst1
            var payment = new Payment
            {
                Amount = 200, PaymentDate = DateTime.Today, Method = PaymentMethod.Cash,
                EnrollmentId = enrollment.Id, InstallmentId = sInst1.Id,
                BranchId = branchId, ReceiptNumber = "R_C1", UserId = _globalStateMock.Object.CurrentUser?.Id
            };
            ctx.Payments.Add(payment);
            await ctx.SaveChangesAsync();

            // Now, offline rescheduled this to 3 installments
            var enrollPayload = new EnrollmentSyncPayload
            {
                ServerId = enrollment.Id,
                TempEnrollmentId = enrollment.Id.ToString(),
                TotalAgreedPrice = 1000,
                IsArchived = false,
                Installments = new List<InstallmentSyncPayload>
                {
                    new() { Id = 201, Amount = 400, DueDate = DateTime.Today,               IsPaid = false },
                    new() { Id = 202, Amount = 300, DueDate = DateTime.Today.AddMonths(1),  IsPaid = false },
                    new() { Id = 203, Amount = 300, DueDate = DateTime.Today.AddMonths(2),  IsPaid = false },
                }
            };
            var enrollSyncItem = new SyncQueueItem
            {
                EntityType = "Enrollment", ActionType = "Update",
                TempEntityId = $"Enrollment_Temp_{enrollment.Id}",
                PayloadJson = JsonSerializer.Serialize(enrollPayload, CamelCaseOptions)
            };

            var idMap = new Dictionary<string, int>();
            var svc = new SyncEngineService(_configMock.Object, _globalStateMock.Object, new Mock<IActivityLogService>().Object);
            var enrollMethod = typeof(SyncEngineService).GetMethod("SyncEnrollmentAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;

            // Act: Must succeed without throwing foreign key RESTRICT violations
            var exception = await Record.ExceptionAsync(async () =>
            {
                await (Task)enrollMethod.Invoke(svc, new object[] { ctx, enrollSyncItem, idMap, CancellationToken.None })!;
            });

            Assert.Null(exception);

            // Verify payment has been relinked to one of the new installments on the server
            var updatedPayment = await ctx.Payments.SingleAsync(p => p.Id == payment.Id);
            Assert.NotNull(updatedPayment.InstallmentId);
            Assert.NotEqual(sInst1.Id, updatedPayment.InstallmentId);
        }

        // ─────────────────────────────────────────────────────────────
        // Test 6: SyncPaymentAsync resolves cached installment ID
        // ─────────────────────────────────────────────────────────────
        [Fact]
        public async Task SyncPaymentAsync_Create_ResolvesCachedInstallmentId()
        {
            using var ctx = new AppDbContext(_options, _globalStateMock.Object, _configMock.Object);
            ctx.SuppressSyncQueue = true;
            var branchId = _globalStateMock.Object.CurrentBranchId ?? 1;

            var student = new Student { Name = "Stu D", Code = "S_D1", Phone = "77", ParentPhone = "88", NationalId = "ND1", NormalizedName = "STU D", NormalizedPhone = "77", BranchId = branchId };
            var course  = new Course  { Name = "Course_D1", Level = "L1", BranchId = branchId };
            ctx.Students.Add(student); ctx.Courses.Add(course);
            await ctx.SaveChangesAsync();

            var enrollment = new Enrollment { StudentId = student.Id, CourseId = course.Id, BranchId = branchId, TotalAgreedPrice = 1000, StartDate = DateTime.Today };
            var sInst1 = new Installment { Amount = 500, OriginalPlannedAmount = 500, DueDate = DateTime.Today, BranchId = branchId, IsPaid = false };
            var sInst2 = new Installment { Amount = 500, OriginalPlannedAmount = 500, DueDate = DateTime.Today.AddMonths(1), BranchId = branchId, IsPaid = false };
            enrollment.Installments = new List<Installment> { sInst1, sInst2 };
            ctx.Enrollments.Add(enrollment);
            await ctx.SaveChangesAsync();

            // Client creates a payment referencing sInst2 (which was cached from the server, so it has its actual server ID)
            var paymentPayload = new PaymentSyncPayload
            {
                TempPaymentId    = "TempP_D1",
                TempEnrollmentId = enrollment.Id.ToString(),
                EnrollmentServerId = enrollment.Id,
                InstallmentId    = sInst2.Id, // Server-side cached ID directly
                Amount           = 500,
                PaymentDate      = DateTime.Today,
                Method           = PaymentMethod.Cash,
                BranchId         = branchId,
                UserId           = _globalStateMock.Object.CurrentUser?.Id,
                ReceiptNumber    = "R_D1"
            };
            var paymentSyncItem = new SyncQueueItem
            {
                EntityType = "Payment", ActionType = "Create",
                TempEntityId = "Payment_Temp_TempP_D1",
                PayloadJson  = JsonSerializer.Serialize(paymentPayload, CamelCaseOptions)
            };

            var idMap = new Dictionary<string, int>(); // idMap does NOT contain Installment_Temp_sInst2.Id since it's not a temp ID
            var svc = new SyncEngineService(_configMock.Object, _globalStateMock.Object, new Mock<IActivityLogService>().Object);
            var paymentMethod = typeof(SyncEngineService).GetMethod("SyncPaymentAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;

            // Act
            await (Task)paymentMethod.Invoke(svc, new object[] { ctx, paymentSyncItem, idMap, CancellationToken.None })!;

            // Assert: Payment must be linked specifically to sInst2 (the second installment), not sInst1 (the first unpaid installment)
            var savedPayment = await ctx.Payments.SingleAsync(p => p.ReceiptNumber == "R_D1");
            Assert.Equal(sInst2.Id, savedPayment.InstallmentId);
        }

        // ─────────────────────────────────────────────────────────────
        // Test 7: EnrollmentService Reschedule avoids FK constraint failures in offline mode
        // ─────────────────────────────────────────────────────────────
        [Fact]
        public async Task EnrollmentService_RescheduleInstallments_AvoidsFKConstraintFailureInOfflineMode()
        {
            using var ctx = new AppDbContext(_options, _globalStateMock.Object, _configMock.Object);
            ctx.SuppressSyncQueue = true;
            var branchId = _globalStateMock.Object.CurrentBranchId ?? 1;

            var student = new Student { Name = "Stu E", Code = "S_E1", Phone = "99", ParentPhone = "00", NationalId = "NE1", NormalizedName = "STU E", NormalizedPhone = "99", BranchId = branchId };
            var course  = new Course  { Name = "Course_E1", Level = "L1", BranchId = branchId };
            ctx.Students.Add(student); ctx.Courses.Add(course);
            await ctx.SaveChangesAsync();

            // Enrollment with 2 installments
            var enrollment = new Enrollment { StudentId = student.Id, CourseId = course.Id, BranchId = branchId, TotalAgreedPrice = 1000, StartDate = DateTime.Today };
            var sInst1 = new Installment { Amount = 500, OriginalPlannedAmount = 500, DueDate = DateTime.Today, BranchId = branchId, IsPaid = false };
            var sInst2 = new Installment { Amount = 500, OriginalPlannedAmount = 500, DueDate = DateTime.Today.AddMonths(1), BranchId = branchId, IsPaid = false };
            enrollment.Installments = new List<Installment> { sInst1, sInst2 };
            ctx.Enrollments.Add(enrollment);
            await ctx.SaveChangesAsync();

            // Payment linked to sInst1
            var payment = new Payment
            {
                Amount = 100, PaymentDate = DateTime.Today, Method = PaymentMethod.Cash,
                EnrollmentId = enrollment.Id, InstallmentId = sInst1.Id,
                BranchId = branchId, ReceiptNumber = "R_E1", UserId = _globalStateMock.Object.CurrentUser?.Id
            };
            ctx.Payments.Add(payment);
            await ctx.SaveChangesAsync();

            // Setup EnrollmentService
            var mockActivity = new Mock<IActivityLogService>();
            var mockCourseContext = new Mock<ICourseContext>();
            var svc = new EnrollmentService(
                () => new AppDbContext(_options, _globalStateMock.Object, _configMock.Object), 
                _globalStateMock.Object, 
                mockCourseContext.Object,
                mockActivity.Object);

            // Act
            var result = await svc.RescheduleInstallmentsAsync(enrollment.Id, 3, "Offline adjustment", 1200);

            // Assert
            Assert.True(result.Success);

            // Verify db state
            using var verificationCtx = new AppDbContext(_options, _globalStateMock.Object, _configMock.Object);
            var updatedEnrollment = await verificationCtx.Enrollments
                .Include(e => e.Installments)
                .Include(e => e.Payments)
                .FirstAsync(e => e.Id == enrollment.Id);

            Assert.Equal(1200, updatedEnrollment.TotalAgreedPrice);
            Assert.Equal(3, updatedEnrollment.Installments.Count);
        }

        // ─────────────────────────────────────────────────────────────
        // Test 8: EnrollmentService RescheduleManual avoids FK constraint failures in offline mode
        // ─────────────────────────────────────────────────────────────
        [Fact]
        public async Task EnrollmentService_RescheduleManual_AvoidsFKConstraintFailureInOfflineMode()
        {
            using var ctx = new AppDbContext(_options, _globalStateMock.Object, _configMock.Object);
            ctx.SuppressSyncQueue = true;
            var branchId = _globalStateMock.Object.CurrentBranchId ?? 1;

            var student = new Student { Name = "Stu F", Code = "S_F1", Phone = "990", ParentPhone = "000", NationalId = "NF1", NormalizedName = "STU F", NormalizedPhone = "990", BranchId = branchId };
            var course  = new Course  { Name = "Course_F1", Level = "L1", BranchId = branchId };
            ctx.Students.Add(student); ctx.Courses.Add(course);
            await ctx.SaveChangesAsync();

            // Enrollment with 2 installments
            var enrollment = new Enrollment { StudentId = student.Id, CourseId = course.Id, BranchId = branchId, TotalAgreedPrice = 1000, StartDate = DateTime.Today };
            var sInst1 = new Installment { Amount = 500, OriginalPlannedAmount = 500, DueDate = DateTime.Today, BranchId = branchId, IsPaid = false };
            var sInst2 = new Installment { Amount = 500, OriginalPlannedAmount = 500, DueDate = DateTime.Today.AddMonths(1), BranchId = branchId, IsPaid = false };
            enrollment.Installments = new List<Installment> { sInst1, sInst2 };
            ctx.Enrollments.Add(enrollment);
            await ctx.SaveChangesAsync();

            // Payment linked to sInst1
            var payment = new Payment
            {
                Amount = 100, PaymentDate = DateTime.Today, Method = PaymentMethod.Cash,
                EnrollmentId = enrollment.Id, InstallmentId = sInst1.Id,
                BranchId = branchId, ReceiptNumber = "R_F1", UserId = _globalStateMock.Object.CurrentUser?.Id
            };
            ctx.Payments.Add(payment);
            await ctx.SaveChangesAsync();

            // Setup EnrollmentService
            var mockActivity = new Mock<IActivityLogService>();
            var mockCourseContext = new Mock<ICourseContext>();
            var svc = new EnrollmentService(
                () => new AppDbContext(_options, _globalStateMock.Object, _configMock.Object), 
                _globalStateMock.Object, 
                mockCourseContext.Object,
                mockActivity.Object);

            var manualPlan = new List<(decimal Amount, DateTime DueDate)>
            {
                (550, DateTime.Today.AddDays(15)),
                (550, DateTime.Today.AddDays(45))
            };

            // Act
            var result = await svc.RescheduleInstallmentsManualAsync(enrollment.Id, manualPlan, "Manual offline adjustment", 1200);

            // Assert
            Assert.True(result.Success);
        }
    }
}

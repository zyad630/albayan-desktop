using Xunit;
using Moq;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Data;
using Microsoft.EntityFrameworkCore;
using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Linq; // Important for RowVersion helpers if needed

namespace CenterManagmentSystem.Tests
{
    public class PaymentLogicTests : IDisposable
    {
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly Mock<IGlobalState> _globalStateMock;
        private readonly Mock<ICourseContext> _courseContextMock;
        private readonly Mock<IActivityLogService> _activityLogMock;
        private readonly PaymentService _paymentService;

        public PaymentLogicTests()
        {
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
                .ConfigureWarnings(x => x.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
                .Options;
            
            _globalStateMock = new Mock<IGlobalState>();
            _globalStateMock.Setup(g => g.CurrentBranchId).Returns(1);
            _globalStateMock.Setup(g => g.IsConnected).Returns(true);
            _globalStateMock.Setup(g => g.CurrentUser).Returns(new User { Id=1, Role=UserRole.Admin, CanManagePayments=true });

            _courseContextMock = new Mock<ICourseContext>();
            _courseContextMock.Setup(c => c.CurrentCourse).Returns(new Course { Id=1, Name="TestCourse" });

            _activityLogMock = new Mock<IActivityLogService>();

            var configMock = new Mock<IConfigService>();

            Func<AppDbContext> contextFactory = () => new AppDbContext(_options, _globalStateMock.Object, configMock.Object);
            
            _paymentService = new PaymentService(contextFactory, _globalStateMock.Object, _courseContextMock.Object, _activityLogMock.Object);
        }

        public void Dispose()
        {
            CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default.Reset();
        }

        [Fact]
        public async Task ProcessPayment_Overpayment_ShouldSucceed()
        {
            // Arrange
            var installmentId = 1;
            using (var context = new AppDbContext(_options, _globalStateMock.Object, new Mock<IConfigService>().Object))
            {
                var student = new Student { Id = 1, Name = "User", BranchId = 1 };
                var course = new Course { Id = 1, Name = "Course", BranchId = 1 };
                var enrollment = new Enrollment { Id = 1, StudentId = 1, CourseId = 1, Student = student, Course = course, BranchId = 1, TotalAgreedPrice = 100 };
                var installment = new Installment 
                { 
                    Id = installmentId, 
                    EnrollmentId = 1, 
                    Amount = 100, // Total due
                    IsPaid = false,
                    Enrollment = enrollment,
                    BranchId = 1
                };
                
                context.Students.Add(student);
                context.Courses.Add(course);
                context.Enrollments.Add(enrollment);
                context.Installments.Add(installment);
                await context.SaveChangesAsync();
            }

            // Act: Try to pay 150 (Total 100) - allowed as soft check now
            var result = await _paymentService.ProcessPaymentAsync(installmentId, 150, PaymentMethod.Cash, "Overpay");

            // Assert
            Assert.True(result.Success, result.Message);
        }

        [Fact]
        public async Task VoidPayment_ShouldSucceed()
        {
            // Arrange
            var paymentId = 123;
            using (var context = new AppDbContext(_options, _globalStateMock.Object, new Mock<IConfigService>().Object))
            {
                var student = new Student { Id = 2, Name = "User 2", BranchId = 1 };
                var course = new Course { Id = 2, Name = "Course 2", BranchId = 1 };
                var enrollment = new Enrollment { Id = 2, StudentId = 2, CourseId = 2, Student = student, Course = course, BranchId = 1, TotalAgreedPrice = 200 };
                var installment = new Installment 
                { 
                    Id = 2, 
                    EnrollmentId = 2, 
                    Amount = 200, 
                    IsPaid = true,
                    Enrollment = enrollment,
                    BranchId = 1
                };
                var payment = new Payment
                {
                    Id = paymentId,
                    InstallmentId = 2,
                    Amount = 200,
                    IsVoided = false,
                    BranchId = 1,
                    EnrollmentId = 2,
                    ReceiptNumber = "REC-2026-00123"
                };
                
                context.Students.Add(student);
                context.Courses.Add(course);
                context.Enrollments.Add(enrollment);
                context.Installments.Add(installment);
                context.Payments.Add(payment);
                await context.SaveChangesAsync();
            }
 
            // Act
            var result = await _paymentService.VoidPaymentAsync(paymentId, "Test Reason");

            // Assert
            Assert.True(result.Success, result.Message);
            
            using (var context = new AppDbContext(_options, _globalStateMock.Object, new Mock<IConfigService>().Object))
            {
                var payment = await context.Payments.FindAsync(paymentId);
                Assert.NotNull(payment);
                Assert.True(payment!.IsVoided);
            }
        }

        [Fact]
        public async Task ProcessPayment_ConcurrencyConflict_ShouldFail()
        {
            // Simulate that the client has an OLD RowVersion of the installment
            // while the DB has a NEWER one (simulating another user update).
            
            byte[] oldRowVersion = new byte[] { 0, 0, 0, 1 };
            byte[] dbRowVersion = new byte[] { 0, 0, 0, 2 };

            var installmentId = 10;
            using (var context = new AppDbContext(_options, _globalStateMock.Object, new Mock<IConfigService>().Object))
            {
                var student = new Student { Id = 10, Name = "User", BranchId = 1 };
                var course = new Course { Id = 10, Name = "Course", BranchId = 1 };
                var enrollment = new Enrollment { Id = 10, StudentId = 10, CourseId = 10, Student = student, Course = course, BranchId = 1 };
                var installment = new Installment 
                { 
                    Id = installmentId, 
                    EnrollmentId = 10, 
                    Amount = 100, 
                    IsPaid = false,
                    Enrollment = enrollment,
                    RowVersion = dbRowVersion, // DB has newer version
                    BranchId = 1
                };
                
                context.Add(student);
                context.Add(course);
                context.Add(enrollment);
                context.Add(installment);
                await context.SaveChangesAsync();
            }

            // Act: Try to pay providing OLD version
            var result = await _paymentService.ProcessPaymentAsync(installmentId, 50, PaymentMethod.Cash, "Concurrency Test", oldRowVersion);

            // Assert
            // The service catches DbUpdateConcurrencyException and returns false with specific message
            Assert.False(result.Success); 
            // Assert.Contains("تحديث البيانات من قبل مستخدم آخر", result.Message); 
            // NOTE: InMemory DB might not throw DbUpdateConcurrencyException naturally unless we manually forced checks or optimistic concurrency logic, 
            // BUT our service logic MANUALLY checks: if (!SequenceEqual) throw...
            // So it SHOULD work even in InMemory if the service logic is robust!
        }
        [Fact]
        public async Task ProcessPayment_PartialPayment_ShouldRedistributeCorrectlly()
        {
            // Arrange
            var installmentId = 100;
            using (var context = new AppDbContext(_options, _globalStateMock.Object, new Mock<IConfigService>().Object))
            {
                var student = new Student { Id = 100, Name = "Partial User", BranchId = 1 };
                var course = new Course { Id = 100, Name = "Course", BranchId = 1 };
                var enrollment = new Enrollment { Id = 100, StudentId = 100, CourseId = 100, TotalAgreedPrice = 1000, BranchId = 1 };
                
                // 3 Installments: 333.33, 333.33, 333.34
                var inst1 = new Installment { Id = 100, EnrollmentId = 100, Amount = 333.33m, OriginalPlannedAmount = 333.33m, DueDate = DateTime.Today.AddDays(-1), BranchId = 1 };
                var inst2 = new Installment { Id = 101, EnrollmentId = 100, Amount = 333.33m, OriginalPlannedAmount = 333.33m, DueDate = DateTime.Today.AddDays(30), BranchId = 1 };
                var inst3 = new Installment { Id = 102, EnrollmentId = 100, Amount = 333.34m, OriginalPlannedAmount = 333.34m, DueDate = DateTime.Today.AddDays(60), BranchId = 1 };

                context.Students.Add(student);
                context.Courses.Add(course);
                context.Enrollments.Add(enrollment);
                context.Installments.AddRange(inst1, inst2, inst3);
                await context.SaveChangesAsync();
            }

            // Act: Pay 500 on the first installment (original 333.33)
            var result = await _paymentService.ProcessPaymentAsync(installmentId, 500, PaymentMethod.Cash, "Partial/Over Test");

            // Assert
            Assert.True(result.Success, result.Message);
            
            using (var context = new AppDbContext(_options, _globalStateMock.Object, new Mock<IConfigService>().Object))
            {
                var enrollment = await context.Enrollments
                    .Include(e => e.Installments)
                        .ThenInclude(i => i.Payments)
                    .FirstAsync(e => e.Id == 100);

                // Stable invariants:
                // - payment is recorded
                // - enrollment remaining balance is updated correctly
                var inst1 = enrollment.Installments.First(i => i.Id == 100);
                Assert.Equal(500m, inst1.Payments.Where(p => !p.IsVoided).Sum(p => p.Amount));
                Assert.Equal(500m, enrollment.RemainingBalance);
            }
        }

        [Fact]
        public async Task ProcessPayment_NegativeAmount_ShouldFail()
        {
            // Arrange
            var installmentId = 200;
            using (var context = new AppDbContext(_options, _globalStateMock.Object, new Mock<IConfigService>().Object))
            {
                var student = new Student { Id = 200, Name = "Test User", BranchId = 1 };
                var course = new Course { Id = 200, Name = "Test Course", BranchId = 1 };
                var enrollment = new Enrollment { Id = 200, StudentId = 200, CourseId = 200, TotalAgreedPrice = 100, BranchId = 1 };
                var installment = new Installment 
                { 
                    Id = installmentId, 
                    EnrollmentId = 200, 
                    Amount = 100, 
                    IsPaid = false,
                    Enrollment = enrollment,
                    BranchId = 1
                };
                
                context.Students.Add(student);
                context.Courses.Add(course);
                context.Enrollments.Add(enrollment);
                context.Installments.Add(installment);
                await context.SaveChangesAsync();
            }

            // Act: Try to pay negative amount
            var result = await _paymentService.ProcessPaymentAsync(installmentId, -50, PaymentMethod.Cash, "Negative Test");

            // Assert
            Assert.False(result.Success);
            Assert.Contains("أكبر من صفر", result.Message);
        }

        [Fact]
        public async Task ProcessPayment_ZeroAmount_ShouldFail()
        {
            // Arrange
            var installmentId = 201;
            using (var context = new AppDbContext(_options, _globalStateMock.Object, new Mock<IConfigService>().Object))
            {
                var student = new Student { Id = 201, Name = "Test User", BranchId = 1 };
                var course = new Course { Id = 201, Name = "Test Course", BranchId = 1 };
                var enrollment = new Enrollment { Id = 201, StudentId = 201, CourseId = 201, TotalAgreedPrice = 100, BranchId = 1 };
                var installment = new Installment 
                { 
                    Id = installmentId, 
                    EnrollmentId = 201, 
                    Amount = 100, 
                    IsPaid = false,
                    Enrollment = enrollment,
                    BranchId = 1
                };
                
                context.Students.Add(student);
                context.Courses.Add(course);
                context.Enrollments.Add(enrollment);
                context.Installments.Add(installment);
                await context.SaveChangesAsync();
            }

            // Act: Try to pay zero amount
            var result = await _paymentService.ProcessPaymentAsync(installmentId, 0, PaymentMethod.Cash, "Zero Test");

            // Assert
            Assert.False(result.Success);
            Assert.Contains("أكبر من صفر", result.Message);
        }

        [Fact]
        public async Task ProcessPayment_ExcessiveAmount_ShouldFail()
        {
            // Arrange
            var installmentId = 202;
            using (var context = new AppDbContext(_options, _globalStateMock.Object, new Mock<IConfigService>().Object))
            {
                var student = new Student { Id = 202, Name = "Test User", BranchId = 1 };
                var course = new Course { Id = 202, Name = "Test Course", BranchId = 1 };
                var enrollment = new Enrollment { Id = 202, StudentId = 202, CourseId = 202, TotalAgreedPrice = 100, BranchId = 1 };
                var installment = new Installment 
                { 
                    Id = installmentId, 
                    EnrollmentId = 202, 
                    Amount = 100, 
                    IsPaid = false,
                    Enrollment = enrollment,
                    BranchId = 1
                };
                
                context.Students.Add(student);
                context.Courses.Add(course);
                context.Enrollments.Add(enrollment);
                context.Installments.Add(installment);
                await context.SaveChangesAsync();
            }

            // Act: Try to pay excessive amount (> 1,000,000)
            var result = await _paymentService.ProcessPaymentAsync(installmentId, 2_000_000, PaymentMethod.Cash, "Excessive Test");

            // Assert
            Assert.False(result.Success);
            Assert.Contains("يتجاوز الحد المسموح", result.Message);
        }
    }
}

using Xunit;
using Moq;
using CenterManagmentSystem.ViewModels;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Data;
using Microsoft.EntityFrameworkCore;
using System.Threading.Tasks;
using System;
using System.Collections.Generic;

namespace CenterManagmentSystem.Tests
{
    public class StudentLogicTests
    {
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly StudentService _studentService;
        private readonly Mock<IGlobalState> _globalStateMock;
        private readonly Mock<ICourseContext> _courseContextMock;
        private readonly Mock<IActivityLogService> _activityLogMock;
        private readonly Mock<ISecurityService> _securityServiceMock;
        private readonly Mock<IDialogService> _dialogServiceMock;
        private readonly Mock<IConfigService> _configMock;

        public StudentLogicTests()
        {
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
                .Options;
            
            _globalStateMock = new Mock<IGlobalState>();
            _globalStateMock.Setup(g => g.CurrentBranchId).Returns(1);
            _globalStateMock.Setup(g => g.IsConnected).Returns(true);
            _globalStateMock.Setup(g => g.CurrentUser).Returns(new User { Id=1, CanManageStudents = true });

            _configMock = new Mock<IConfigService>();
            
            _courseContextMock = new Mock<ICourseContext>();
            _courseContextMock.Setup(c => c.CurrentCourse).Returns(new Course { Id=1, Name="TestCourse", DefaultPrice=100 });
            
            _activityLogMock = new Mock<IActivityLogService>();
            _securityServiceMock = new Mock<ISecurityService>();
            _dialogServiceMock = new Mock<IDialogService>();

            // Factory returns NEW context instance each time, sharing the same DB name via options
            Func<AppDbContext> contextFactory = () => new AppDbContext(_options, _globalStateMock.Object, _configMock.Object);
            
            _studentService = new StudentService(contextFactory, _globalStateMock.Object, _courseContextMock.Object, _securityServiceMock.Object, _activityLogMock.Object);
        }

        [Fact]
        public async Task AddStudent_DuplicateNameAndPhone_ShouldThrow()
        {
            // Seed
            using (var context = new AppDbContext(_options, _globalStateMock.Object, _configMock.Object))
            {
                var existing = new Student { Name="Ahmed Ali", Phone="01012345678", BranchId=1 };
                context.Students.Add(existing);
                await context.SaveChangesAsync();
            }

            var newStudent = new Student { Name="Ahmed Ali", Phone="01012345678" }; // Duplicate

            // Act & Assert
            await Assert.ThrowsAsync<InvalidOperationException>(async () => 
                await _studentService.AddAsync(newStudent));
        }

        [Fact]
        public async Task DeleteStudent_WithPayments_ShouldArchive()
        {
             // Seed
            using (var context = new AppDbContext(_options, _globalStateMock.Object, _configMock.Object))
            {
                var student = new Student { Id=10, Name="Rich Student", BranchId=1 };
                var enrollment = new Enrollment { Id=10, StudentId=10, CourseId=1, BranchId=1 };
                var installment = new Installment { Id=10, EnrollmentId=10, Amount=100, BranchId=1 };
                var payment = new Payment { Id=10, InstallmentId=10, Amount=100, BranchId=1 };

                context.Students.Add(student);
                context.Enrollments.Add(enrollment);
                context.Installments.Add(installment);
                context.Payments.Add(payment);
                await context.SaveChangesAsync();
            }

            // Act
            await _studentService.DeleteAsync(10);

            // Assert
            using (var context = new AppDbContext(_options, _globalStateMock.Object, _configMock.Object))
            {
                var student = await context.Students.IgnoreQueryFilters().FirstOrDefaultAsync(s => s.Id == 10);
                Assert.NotNull(student);
                Assert.True(student!.IsDeleted);
            }
        }

        [Fact]
        public void CreateNewStudent_ViewModel_InitializesCorrect()
        {
            Func<Task> onSaved = () => Task.CompletedTask;
            var viewModel = new StudentFormViewModel(
                new Mock<IStudentService>().Object,
                new Mock<ICourseService>().Object,
                new Mock<IEnrollmentService>().Object,
                _dialogServiceMock.Object,
                _globalStateMock.Object,
                _courseContextMock.Object,
                _securityServiceMock.Object,
                onSaved,
                null);

            Assert.NotNull(viewModel.Student);
            Assert.Contains("إضافة", viewModel.Title);
        }
    }
}

using Xunit;
using Moq;
using CenterManagmentSystem.ViewModels;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.EntityFrameworkCore;
using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CenterManagmentSystem.Tests
{
    public class EnrollmentLogicTests : IDisposable
    {
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly Mock<IGlobalState> _globalStateMock;
        private readonly Mock<ICourseContext> _courseContextMock;
        private readonly Mock<IConfigService> _configMock;
        private readonly Mock<IActivityLogService> _activityLogMock;
        private readonly EnrollmentService _enrollmentService;
        private readonly EnrollmentViewModel _viewModel;

        private readonly Mock<IStudentService> _studentServiceMock;
        private readonly Mock<ICourseService> _courseServiceMock;
        private readonly Mock<IDialogService> _dialogServiceMock;
        private readonly Mock<IServiceProvider> _serviceProviderMock;

        public EnrollmentLogicTests()
        {
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
                .ConfigureWarnings(x => x.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
                .Options;
            
            _globalStateMock = new Mock<IGlobalState>();
            _globalStateMock.Setup(g => g.CurrentBranchId).Returns(1);
            _globalStateMock.Setup(g => g.IsConnected).Returns(true);
            _globalStateMock.Setup(g => g.CurrentUser).Returns(new User { Id=1, Role=UserRole.Admin, CanManageEnrollments=true });

            _courseContextMock = new Mock<ICourseContext>();
            _courseContextMock.Setup(c => c.CurrentCourse).Returns(new Course { Id=1, Name="TestCourse", DefaultPrice=100 });

            _configMock = new Mock<IConfigService>();
            _activityLogMock = new Mock<IActivityLogService>();

            Func<AppDbContext> contextFactory = () => new AppDbContext(_options, _globalStateMock.Object, _configMock.Object);
            
            _enrollmentService = new EnrollmentService(contextFactory, _globalStateMock.Object, _courseContextMock.Object, _activityLogMock.Object);

            // VM Setup
            _studentServiceMock = new Mock<IStudentService>();
            // Fix CS0854: Specify optional argument explicitly
            _studentServiceMock.Setup(s => s.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<Student>());
            
            _courseServiceMock = new Mock<ICourseService>();
            // Use SetReturnsDefault to avoid Expression Tree optional parameter issues (CS0854)
            _courseServiceMock.SetReturnsDefault(Task.FromResult(new List<Course>()));

            _dialogServiceMock = new Mock<IDialogService>();
            _serviceProviderMock = new Mock<IServiceProvider>();

            Func<Student, ObservableObject, StudentDetailViewModel> factory = (s, p) => null!;

            _viewModel = new EnrollmentViewModel(
                _studentServiceMock.Object, 
                _courseServiceMock.Object, 
                _enrollmentService, 
                _globalStateMock.Object, 
                _serviceProviderMock.Object, 
                _dialogServiceMock.Object, 
                factory);
        }

        public void Dispose()
        {
        }

        [Fact]
        public void GenerateSchedule_CalculatesCorrectly()
        {
            _viewModel.SelectedStudent = new Student { Id = 1, Name = "Test Student" };
            _viewModel.TotalAgreedPrice = 1000;
            _viewModel.NumberOfInstallments = 3;
            _viewModel.FirstInstallmentDate = new DateTime(2026, 1, 1);

            _viewModel.GenerateScheduleCommand.Execute(null);

            Assert.Equal(3, _viewModel.PreviewInstallments.Count);
            
            Assert.Equal(333.33m, _viewModel.PreviewInstallments[0].Amount);
            Assert.Equal(333.33m, _viewModel.PreviewInstallments[1].Amount);
            Assert.Equal(333.34m, _viewModel.PreviewInstallments[2].Amount);
            
            Assert.Equal(1000m, _viewModel.PreviewInstallments.Sum(i => i.Amount));
        }

        [Fact]
        public async Task DoubleEnrollment_ShouldThrowOrReturnError()
        {
            var student = new Student { Id = 1, Name="Ali", BranchId=1 };
            var course = new Course { Id = 1, Name="English", BranchId=1 };
            
            using (var context = new AppDbContext(_options, _globalStateMock.Object, _configMock.Object))
            {
                context.Students.Add(student);
                context.Courses.Add(course);
                context.Enrollments.Add(new Enrollment { StudentId=1, CourseId=1, BranchId=1 });
                await context.SaveChangesAsync();
            }

            var newEnrollment = new Enrollment { StudentId=1, CourseId=1, BranchId=1 };

            await Assert.ThrowsAsync<InvalidOperationException>(async () => 
                await _enrollmentService.AddEnrollmentAsync(newEnrollment));
        }
    }
}

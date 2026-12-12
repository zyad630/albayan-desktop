using Xunit;
using Moq;
using CenterManagmentSystem.ViewModels;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Data;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Threading;
using Microsoft.EntityFrameworkCore;
using System;
using System.Linq;

namespace CenterManagmentSystem.Tests
{
    public class ReportFilteringTests : IDisposable
    {
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly Mock<ICourseService> _courseServiceMock;
        private readonly Mock<IExportService> _exportServiceMock;
        private readonly Mock<IDialogService> _dialogServiceMock;
        private readonly Mock<IReportPrintService> _printServiceMock;
        private readonly Mock<ISecurityService> _securityServiceMock;
        private readonly Mock<IGlobalState> _globalStateMock;
        private readonly Func<Course, CourseReportViewModel> _courseReportFactory;
        private readonly Func<AppDbContext> _contextFactory;
        
        public ReportFilteringTests()
        {
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
                .Options;
            
            // Mock dependencies for Context
            _globalStateMock = new Mock<IGlobalState>();
            // Simulate Branch 1 context for query filters
            _globalStateMock.Setup(g => g.CurrentBranchId).Returns(1);

            var configMock = new Mock<IConfigService>();

            _contextFactory = () => new AppDbContext(_options, _globalStateMock.Object, configMock.Object);
            
            _exportServiceMock = new Mock<IExportService>();
            _courseServiceMock = new Mock<ICourseService>();
            _dialogServiceMock = new Mock<IDialogService>();
            _printServiceMock = new Mock<IReportPrintService>();
            _securityServiceMock = new Mock<ISecurityService>();

            // For tests, keep decrypt as identity
            _securityServiceMock.Setup(s => s.Decrypt(It.IsAny<string>())).Returns<string>(x => x);

            _courseReportFactory = _ => null!;
        }

        public void Dispose()
        {
            // Clean up any messenger registrations from ViewModels created during tests
            CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default.Reset();
            using var context = _contextFactory();
            context.Database.EnsureDeleted();
        }

        [Fact]
        public async Task Initialize_WithNoCourseSelected_ShouldHaveEmptyStudentList()
        {
             // Arrange
            _courseServiceMock.Setup(s => s.GetAllAsync(It.IsAny<bool>())).ReturnsAsync(new List<Course>());

            var viewModel = new ReportViewModel(
                _contextFactory,
                _exportServiceMock.Object,
                _courseServiceMock.Object,
                _dialogServiceMock.Object,
                _globalStateMock.Object,
                _courseReportFactory,
                _securityServiceMock.Object,
                _printServiceMock.Object
            );

            // Act
            await viewModel.InitializeAsync();

            // Assert
            Assert.Empty(viewModel.Students);
            Assert.Empty(viewModel.FilteredStudents);
        }

        [Fact]
        public async Task SwitchingCourse_ShouldOnlyShowEnrolledStudents()
        {
            // Arrange
            var course1 = new Course { Id = 1, Name = "Course 1", DefaultPrice = 100, BranchId = 1 };
            var course2 = new Course { Id = 2, Name = "Course 2", DefaultPrice = 200, BranchId = 1 };
            
            var s1 = new Student { Id = 1, Name = "AhmedInCourse1", Phone="123", NationalId="111", BranchId = 1 };
            var s2 = new Student { Id = 2, Name = "MonaInCourse2", Phone="456", NationalId="222", BranchId = 1 };

            var e1 = new Enrollment { Id=1, StudentId = 1, CourseId = 1, Student = s1, Course = course1, BranchId = 1 };
            var e2 = new Enrollment { Id=2, StudentId = 2, CourseId = 2, Student = s2, Course = course2, BranchId = 1 };
            
            s1.Enrollments = new List<Enrollment> { e1 };
            s2.Enrollments = new List<Enrollment> { e2 };
            course1.Enrollments = new List<Enrollment> { e1 };
            course2.Enrollments = new List<Enrollment> { e2 };
            
            using (var context = _contextFactory())
            {
                context.Courses.AddRange(course1, course2);
                context.Students.AddRange(s1, s2);
                context.Enrollments.AddRange(e1, e2);
                await context.SaveChangesAsync();
            }

            _courseServiceMock.Setup(s => s.GetAllAsync(It.IsAny<bool>())).ReturnsAsync(new List<Course> { course1, course2 });

            var viewModel = new ReportViewModel(
                _contextFactory,
                _exportServiceMock.Object,
                _courseServiceMock.Object,
                _dialogServiceMock.Object,
                _globalStateMock.Object,
                _courseReportFactory,
                _securityServiceMock.Object,
                _printServiceMock.Object
            );

            await viewModel.InitializeAsync();

            // Act 1: Select Course 1
            viewModel.SelectedCourse = course1;
            
            // Allow async void / semaphore to complete.
            await Task.Delay(200); 

            // Assert 1: Only Ahmed should be visible
            Assert.Single(viewModel.Students);
            Assert.Equal("AhmedInCourse1", viewModel.Students[0].Name);

            // Act 2: Select Course 2
            viewModel.SelectedCourse = course2;
            await Task.Delay(200);

            // Assert 2: Only Mona should be visible
            Assert.Single(viewModel.Students);
            Assert.Equal("MonaInCourse2", viewModel.Students[0].Name);

            // Act 3: Deselect (Null)
            viewModel.SelectedCourse = null;
            await Task.Delay(200);

            // Assert 3: Empty
            Assert.Empty(viewModel.Students);
        }
    }
}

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
using System.Linq;
using System.Collections.ObjectModel;

namespace CenterManagmentSystem.Tests
{
    public class ReportLogicTests : IDisposable
    {
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly Mock<IExportService> _exportServiceMock;
        private readonly Mock<ICourseService> _courseServiceMock;
        private readonly Mock<IReportPrintService> _printServiceMock;
        private readonly Mock<IDialogService> _dialogServiceMock;
        private readonly Mock<ISecurityService> _securityServiceMock;
        private readonly Mock<IGlobalState> _globalStateMock;
        private readonly ReportViewModel _viewModel;

        public ReportLogicTests()
        {
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
                .Options;
            
            _exportServiceMock = new Mock<IExportService>();
            _courseServiceMock = new Mock<ICourseService>();
            _printServiceMock = new Mock<IReportPrintService>();
            _dialogServiceMock = new Mock<IDialogService>();
            _securityServiceMock = new Mock<ISecurityService>();
            
            _globalStateMock = new Mock<IGlobalState>();
            _globalStateMock.Setup(g => g.CurrentBranchId).Returns(1);
            _globalStateMock.Setup(g => g.CurrentUser).Returns(new User { Id = 1, Username = "admin", Role = UserRole.Admin, CanViewReports = true });

            Func<Course, CourseReportViewModel> courseReportFactory = _ => null!;

            var context = new AppDbContext(_options, _globalStateMock.Object, null!);
            
            _viewModel = new ReportViewModel(
                () => new AppDbContext(_options, _globalStateMock.Object, null!),
                _exportServiceMock.Object,
                _courseServiceMock.Object,
                _dialogServiceMock.Object,
                _globalStateMock.Object,
                courseReportFactory,
                _securityServiceMock.Object,
                _printServiceMock.Object);
            
            _viewModel.SelectedCourse = new Course { Id = 1, Name = "TestCourse" };
        }

        [Fact]
        public async Task ExportToExcel_ShouldCallServiceWithCorrectData()
        {
            // Arrange
            using (var context = new AppDbContext(_options, _globalStateMock.Object, null!))
            {
                var student = new Student { Id = 1, Name = "Ali", Phone = "010", BranchId = 1 };
                var course = new Course { Id = 1, Name = "TestCourse", BranchId = 1 };
                var enrollment = new Enrollment { Id = 1, StudentId = 1, CourseId = 1, Student = student, Course = course, BranchId = 1 };
                var installment = new Installment 
                { 
                    Id = 1, 
                    EnrollmentId = 1, 
                    Amount = 100, 
                    DueDate = new DateTime(2026, 1, 1),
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

            // Act
            await _viewModel.ExportToExcelCommand.ExecuteAsync(null);

            // Assert
            _exportServiceMock.Verify(s => s.ExportToExcelAsync<Moq.It.IsAnyType>(
                It.IsAny<IEnumerable<Moq.It.IsAnyType>>(),
                "Installments_Report",
                It.Is<string>(t => t.StartsWith("تقرير أقساط"))), Times.Once);
        }

        [Fact]
        public async Task PrintReport_ShouldCallServiceWithCorrectData()
        {
            // Arrange
            using (var context = new AppDbContext(_options, _globalStateMock.Object, null!))
            {
                var student = new Student { Id = 2, Name = "Ali 2", Phone = "011", BranchId = 1 };
                var course = new Course { Id = 1, Name = "TestCourse", BranchId = 1 };
                var enrollment = new Enrollment { Id = 2, StudentId = 2, CourseId = 1, Student = student, Course = course, BranchId = 1 };
                var installment = new Installment 
                { 
                    Id = 2, 
                    EnrollmentId = 2, 
                    Amount = 100, 
                    DueDate = DateTime.Today.AddDays(10),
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

            _viewModel.FromDate = DateTime.Today.AddDays(-5);
            _viewModel.ToDate = DateTime.Today.AddDays(20);
            _viewModel.StatusFilter = InstallmentStatusFilter.Pending;

            // Act
            await _viewModel.PrintReportCommand.ExecuteAsync(null);

            // Assert
            _printServiceMock.Verify(s => s.PrintInstallmentsReportAsync(
                It.Is<List<Installment>>(l => l.Count == 1),
                It.IsAny<DateTime>(),
                It.IsAny<DateTime>(),
                InstallmentStatusFilter.Pending), Times.Once);
        }

        [Fact]
        public async Task PrintReport_NoData_ShouldShowWarning()
        {
            // Arrange - DB is empty

            // Act
            await _viewModel.PrintReportCommand.ExecuteAsync(null);

            // Assert
            _printServiceMock.Verify(s => s.PrintInstallmentsReportAsync(It.IsAny<List<Installment>>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<InstallmentStatusFilter>()), Times.Never);
            _dialogServiceMock.Verify(d => d.ShowWarning("لا توجد بيانات.", It.IsAny<string>()), Times.Once);
        }

        public void Dispose()
        {
            CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default.Reset();
        }
    }
}

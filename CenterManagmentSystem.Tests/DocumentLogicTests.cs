using Xunit;
using Moq;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Data;
using CenterManagmentSystem.ViewModels;
using Microsoft.EntityFrameworkCore;
using System.Threading.Tasks;
using System;
using System.IO;
using System.Threading;
using System.Collections.Generic;

namespace CenterManagmentSystem.Tests
{
    public class DocumentLogicTests
    {
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly Mock<IGlobalState> _globalStateMock;
        private readonly Mock<IConfigService> _configMock;
        private readonly Mock<IActivityLogService> _activityLogMock;

        public DocumentLogicTests()
        {
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
                .Options;

            _globalStateMock = new Mock<IGlobalState>();
            _globalStateMock.Setup(g => g.CurrentBranchId).Returns(1);
            _globalStateMock.Setup(g => g.IsConnected).Returns(true);
            _globalStateMock.Setup(g => g.CurrentUser).Returns(new User { Id = 1, Username = "test_user", CanManageStudents = true });

            _configMock = new Mock<IConfigService>();
            _activityLogMock = new Mock<IActivityLogService>();
        }

        [Fact]
        public async Task SaveDocumentAsync_ValidFile_SavesPhysicalFileAndMetadata()
        {
            // Arrange
            Func<AppDbContext> contextFactory = () => new AppDbContext(_options, _globalStateMock.Object, _configMock.Object);
            
            // Seed parent student so global query filter passes
            using (var context = contextFactory())
            {
                var student = new Student { Id = 123, Name = "Test Student", Phone = "01012345678", BranchId = 1, IsDeleted = false };
                context.Students.Add(student);
                await context.SaveChangesAsync();
            }

            var documentService = new DocumentService(contextFactory, _activityLogMock.Object);

            string tempSourceFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, $"temp_source_{Guid.NewGuid():N}.txt");
            File.WriteAllText(tempSourceFile, "Dummy document content");

            try
            {
                // Act
                var doc = await documentService.SaveDocumentAsync(
                    studentId: 123,
                    sourceFilePath: tempSourceFile,
                    documentType: "شهادة ميلاد",
                    uploadedBy: "test_user",
                    branchId: 1
                );

                // Assert
                Assert.NotNull(doc);
                Assert.Equal(123, doc.StudentId);
                Assert.Equal("شهادة ميلاد", doc.DocumentType);
                Assert.Equal("test_user", doc.UploadedBy);

                // Verify file exists at destination
                string fullPath = documentService.GetDocumentFullPath(doc);
                Assert.True(File.Exists(fullPath));

                // Verify saved in DB
                using (var context = contextFactory())
                {
                    var dbDoc = await context.StudentDocuments.FindAsync(doc.Id);
                    Assert.NotNull(dbDoc);
                    Assert.Equal("شهادة ميلاد", dbDoc.DocumentType);
                }

                // Clean up destination file
                if (File.Exists(fullPath))
                {
                    File.Delete(fullPath);
                }
            }
            finally
            {
                // Clean up source file
                if (File.Exists(tempSourceFile))
                {
                    File.Delete(tempSourceFile);
                }
            }
        }

        [Fact]
        public async Task DeleteDocumentAsync_ExistingDocument_SoftDeletesInDbAndRemovesPhysicalFile()
        {
            // Arrange
            Func<AppDbContext> contextFactory = () => new AppDbContext(_options, _globalStateMock.Object, _configMock.Object);

            // Seed parent student
            using (var context = contextFactory())
            {
                var student = new Student { Id = 123, Name = "Test Student", Phone = "01012345678", BranchId = 1, IsDeleted = false };
                context.Students.Add(student);
                await context.SaveChangesAsync();
            }

            var documentService = new DocumentService(contextFactory, _activityLogMock.Object);

            string tempSourceFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, $"temp_source_{Guid.NewGuid():N}.txt");
            File.WriteAllText(tempSourceFile, "Dummy document content for deletion");

            try
            {
                var doc = await documentService.SaveDocumentAsync(
                    studentId: 123,
                    sourceFilePath: tempSourceFile,
                    documentType: "بطاقة الرقم القومي",
                    uploadedBy: "test_user",
                    branchId: 1
                );

                string destPath = documentService.GetDocumentFullPath(doc);
                Assert.True(File.Exists(destPath));

                // Act
                bool result = await documentService.DeleteDocumentAsync(doc.Id);

                // Assert
                Assert.True(result);
                Assert.False(File.Exists(destPath)); // Should delete physical file

                using (var context = contextFactory())
                {
                    // Use IgnoreQueryFilters because soft deleted document will be filtered out by default
                    var dbDoc = await context.StudentDocuments.IgnoreQueryFilters().FirstOrDefaultAsync(sd => sd.Id == doc.Id);
                    Assert.NotNull(dbDoc);
                    Assert.True(dbDoc.IsDeleted); // Should be soft-deleted in DB
                }
            }
            finally
            {
                if (File.Exists(tempSourceFile))
                {
                    File.Delete(tempSourceFile);
                }
            }
        }

        [Fact]
        public async Task RenameDocumentCommand_ValidInput_UpdatesDocumentTypeInDb()
        {
            // Arrange
            Func<AppDbContext> contextFactory = () => new AppDbContext(_options, _globalStateMock.Object, _configMock.Object);

            // Seed Student and Document
            using (var context = contextFactory())
            {
                var student = new Student { Id = 456, Name = "Test Student 2", Phone = "01099999999", BranchId = 1, IsDeleted = false };
                context.Students.Add(student);

                var doc = new StudentDocument
                {
                    Id = 99,
                    StudentId = 456,
                    DocumentType = "شهادة ميلاد",
                    FileName = "birth.jpg",
                    RelativePath = "StudentDocuments/Student_456/birth.jpg",
                    BranchId = 1,
                    IsDeleted = false
                };
                context.StudentDocuments.Add(doc);
                await context.SaveChangesAsync();
            }

            var dialogServiceMock = new Mock<IDialogService>();
            dialogServiceMock.Setup(d => d.AskForInput(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns("البطاقة الشخصية");

            // Mock other VM requirements
            var studentServiceMock = new Mock<IStudentService>();
            studentServiceMock.Setup(s => s.GetByIdWithDetailsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Student { Id = 456, Name = "Test Student 2", BranchId = 1 });

            var enrollmentServiceMock = new Mock<IEnrollmentService>();
            var paymentServiceMock = new Mock<IPaymentService>();
            var courseServiceMock = new Mock<ICourseService>();
            var financialCalculatorMock = new Mock<IFinancialCalculator>();
            var serviceProviderMock = new Mock<IServiceProvider>();

            var documentService = new DocumentService(contextFactory, _activityLogMock.Object);
            var scannerService = new ScannerService();

            // Access/simulate private service dependencies by registering them or assigning if VM constructs them
            // In VM: _documentService = _serviceProvider.GetRequiredService<IDocumentService>();
            // Since _serviceProvider is mocked, we need to setup GetService to return IDocumentService and ScannerService.
            serviceProviderMock.Setup(sp => sp.GetService(typeof(IDocumentService))).Returns(documentService);
            serviceProviderMock.Setup(sp => sp.GetService(typeof(ScannerService))).Returns(scannerService);

            var studentToLoad = new Student { Id = 456, Name = "Test Student 2", BranchId = 1 };

            var viewModel = new StudentProfileViewModel(
                studentToLoad,
                studentServiceMock.Object,
                paymentServiceMock.Object,
                enrollmentServiceMock.Object,
                courseServiceMock.Object,
                _activityLogMock.Object,
                financialCalculatorMock.Object,
                serviceProviderMock.Object,
                dialogServiceMock.Object,
                new Mock<ISecurityService>().Object,
                _globalStateMock.Object,
                null!,
                contextFactory
            );

            // Re-run constructor initialization logic dependencies
            var docToRename = new StudentDocument { Id = 99, DocumentType = "شهادة ميلاد" };

            // Act
            await viewModel.RenameDocument(docToRename);

            // Assert
            using (var context = contextFactory())
            {
                var dbDoc = await context.StudentDocuments.FindAsync(99);
                Assert.NotNull(dbDoc);
                Assert.Equal("البطاقة الشخصية", dbDoc.DocumentType);
            }
        }
    }
}

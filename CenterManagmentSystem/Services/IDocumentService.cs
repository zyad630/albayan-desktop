using System.Collections.Generic;
using System.Threading.Tasks;
using CenterManagmentSystem.Models;

namespace CenterManagmentSystem.Services;

public interface IDocumentService
{
    Task<List<StudentDocument>> GetDocumentsByStudentIdAsync(int studentId);
    Task<StudentDocument> SaveDocumentAsync(int studentId, string sourceFilePath, string documentType, string uploadedBy, int branchId);
    Task<bool> DeleteDocumentAsync(int documentId);
    string GetDocumentFullPath(StudentDocument doc);
    bool DocumentFileExists(StudentDocument doc);
}

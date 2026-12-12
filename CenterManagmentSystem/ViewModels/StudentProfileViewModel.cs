using System.Collections.ObjectModel;
using System.IO;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CenterManagmentSystem.Generic;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using CenterManagmentSystem.Data;
using Microsoft.EntityFrameworkCore;

namespace CenterManagmentSystem.ViewModels;

public partial class StudentProfileViewModel : ObservableObject
{
    private readonly IStudentService _studentService;
    private readonly IPaymentService _paymentService;
    private readonly IEnrollmentService _enrollmentService;
    private readonly ICourseService _courseService;
    private readonly IActivityLogService _activityLogService;
    private readonly IFinancialCalculator _financialCalculator;
    private readonly IServiceProvider _serviceProvider;
    private readonly IDialogService _dialogService;
    private readonly ISecurityService _securityService;
    private readonly Func<Enrollment, GradeManagementViewModel> _gradeManagementViewModelFactory;
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IDocumentService _documentService;
    private readonly ScannerService _scannerService;
    private readonly SemaphoreSlim _loadSemaphore = new(1, 1);
    
    [ObservableProperty]
    private Student _student;

    [ObservableProperty]
    private ObservableCollection<ProfileEnrollmentSummary> _enrollments = new();

    [ObservableProperty]
    private ObservableCollection<Payment> _allPayments = new();

    [ObservableProperty]
    private ObservableCollection<ActivityLog> _studentLogs = new();

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private int _selectedTabIndex = 0; // 0=Details, 1=Enrollments, 2=Payments
    [ObservableProperty]
    private ObservableObject? _parentViewModel;

    [ObservableProperty]
    private StudentAnalysisResult _analysis = new();

    [ObservableProperty]
    private ObservableCollection<StudentDocument> _studentDocuments = new();

    [ObservableProperty]
    private StudentDocument? _selectedDocument;

    [ObservableProperty]
    private string _selectedDocumentType = "شهادة ميلاد";

    [ObservableProperty]
    private bool _isScanningOrImporting;

    public List<string> DocumentTypes { get; } = new() { "شهادة ميلاد", "بطاقة رقم قومي", "شهادة تخرج", "عقد اشتراك", "أخرى" };

    private readonly IGlobalState _globalState;

    public bool CanManageStudents => _globalState.CurrentUser?.CanManageStudents ?? false;
    public bool CanManageEnrollments => _globalState.CurrentUser?.CanManageEnrollments ?? false;
    public bool CanManagePayments => _globalState.CurrentUser?.CanManagePayments ?? false;
    public bool CanViewReports => _globalState.CurrentUser?.CanViewReports ?? false;

    // Computed Properties for Summary
    public decimal TotalPaid => AllPayments.Where(p => !p.IsVoided).Sum(p => p.Amount);
    public decimal TotalDebt => Enrollments.Where(e => !e.Enrollment.IsArchived).Sum(e => e.Remaining);
    public int ActiveCourses => Enrollments.Count(e => !e.Enrollment.IsArchived && e.Remaining > 0); 

    public double OverallTotalPercentage 
    {
        get
        {
            var allGrades = Enrollments.SelectMany(e => e.Enrollment.SubjectGrades).ToList();
            decimal totalEarned = allGrades.Sum(g => g.GradeValue);
            decimal totalMax = allGrades.Sum(g => g.Subject?.MaxGrade ?? 0);
            return totalMax > 0 ? (double)((totalEarned / totalMax) * 100) : 0;
        }
    }

    public List<EnrollmentSubjectGrade> AllGrades => Enrollments
        .Where(e => e.Enrollment?.SubjectGrades != null)
        .SelectMany(e => e.Enrollment.SubjectGrades)
        .ToList();
    public bool HasGrades => AllGrades.Any();

    public StudentProfileViewModel(
        Student student,
        IStudentService studentService,
        IPaymentService paymentService,
        IEnrollmentService enrollmentService,
        ICourseService courseService,
        IActivityLogService activityLogService,
        IFinancialCalculator financialCalculator,
        IServiceProvider serviceProvider,
        IDialogService dialogService,
        ISecurityService securityService,
        IGlobalState globalState,
        Func<Enrollment, GradeManagementViewModel> gradeManagementViewModelFactory,
        Func<AppDbContext> contextFactory,
        int initialTabIndex = 0,
        ObservableObject? parentViewModel = null)
    {
        _student = student;
        _studentService = studentService;
        _paymentService = paymentService;
        _enrollmentService = enrollmentService;
        _courseService = courseService;
        _activityLogService = activityLogService;
        _financialCalculator = financialCalculator;
        _serviceProvider = serviceProvider;
        _dialogService = dialogService;
        _securityService = securityService;
        _globalState = globalState;
        _gradeManagementViewModelFactory = gradeManagementViewModelFactory;
        _contextFactory = contextFactory;
        _documentService = _serviceProvider.GetRequiredService<IDocumentService>();
        _scannerService = _serviceProvider.GetRequiredService<ScannerService>();
        
        SelectedTabIndex = initialTabIndex;
        ParentViewModel = parentViewModel;

        // Messaging for Real-time Connection
        WeakReferenceMessenger.Default.Register<StudentChangedMessage>(this, async (r, m) =>
        {
            if (Student != null) await LoadProfileAsync();
        });

        WeakReferenceMessenger.Default.Register<PaymentChangedMessage>(this, async (r, m) =>
        {
            if (Student != null) await LoadProfileAsync();
        });

        WeakReferenceMessenger.Default.Register<EnrollmentChangedMessage>(this, async (r, m) =>
        {
            if (Student != null) await LoadProfileAsync();
        });

        _ = LoadProfileAsync();
    }

    public void Dispose()
    {
        WeakReferenceMessenger.Default.UnregisterAll(this);
    }

    [RelayCommand]
    public void GoBack()
    {
        if (ParentViewModel != null)
        {
            WeakReferenceMessenger.Default.Send(new NavigationMessage(ParentViewModel));
        }
        else
        {
            // Default fallback
            var studentListVm = _serviceProvider.GetRequiredService<StudentListViewModel>();
            WeakReferenceMessenger.Default.Send(new NavigationMessage(studentListVm));
        }
    }

    private async Task LoadProfileAsync()
    {
        try
        {
            if (!await _loadSemaphore.WaitAsync(0)) return; // Already loading, skip redundant concurrent call
            
            IsLoading = true;
            if (Student == null)
            {
                _dialogService.ShowError("فشل تحميل ملف المتدرب: بيانات المتدرب غير متاحة.");
                return;
            }

            var studentId = Student.Id;

            // 1. Parallel Data Loading for Performance
            var penaltyTask = _enrollmentService.UpdateLatePenaltiesAsync(); // Ensure penalties are fresh
            var studentTask = _studentService.GetByIdWithDetailsAsync(studentId);
            var enrollmentTask = _enrollmentService.GetStudentEnrollmentsAsync(studentId);
            var paymentTask = _paymentService.GetPaymentsByStudentAsync(studentId, includeVoided: true);
            var logTask = _activityLogService?.GetEntityLogsAsync("Student", studentId.ToString()) ?? Task.FromResult<IEnumerable<ActivityLog>>(new List<ActivityLog>());
            var documentTask = _documentService.GetDocumentsByStudentIdAsync(studentId);

            await Task.WhenAll(penaltyTask, studentTask, enrollmentTask, paymentTask, logTask, documentTask);

            var freshStudent = await studentTask;
            var enrollments = await enrollmentTask;
            var payments = await paymentTask;
            var logs = await logTask;
            var docs = await documentTask;

            // 2. Update Properties on UI Thread if needed (though ObservableProperty handles most)
            if (freshStudent != null)
            {
                // DEFENSE: Even if service layer failed to decrypt, sanitize before display
                if (!string.IsNullOrEmpty(freshStudent.NationalId))
                {
                    var nid = freshStudent.NationalId.Trim();
                    // Detect encrypted pattern: long string ending with '='
                    if (nid.Length > 16 && nid.EndsWith("="))
                    {
                        var decrypted = _securityService.Decrypt(nid);
                        // If decryption failed (returned same value), show empty
                        freshStudent.NationalId = (decrypted == nid) ? string.Empty : decrypted;
                    }
                }
                Student = freshStudent;
            }
            
            StudentLogs = new ObservableCollection<ActivityLog>(logs.OrderByDescending(l => l.Timestamp));
            AllPayments = new ObservableCollection<Payment>(payments.OrderByDescending(p => p.PaymentDate));
            StudentDocuments = new ObservableCollection<StudentDocument>(docs);

            if (System.Windows.Application.Current != null)
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    Enrollments.Clear();
                    foreach (var enr in enrollments)
                    {
                        Enrollments.Add(new ProfileEnrollmentSummary(enr, _financialCalculator));
                    }
                });
            }
            else
            {
                Enrollments.Clear();
                foreach (var enr in enrollments)
                {
                    Enrollments.Add(new ProfileEnrollmentSummary(enr, _financialCalculator));
                }
            }

            OnPropertyChanged(nameof(TotalPaid));
            OnPropertyChanged(nameof(TotalDebt));
            OnPropertyChanged(nameof(ActiveCourses));
            OnPropertyChanged(nameof(OverallTotalPercentage));
            OnPropertyChanged(nameof(AllGrades));
            OnPropertyChanged(nameof(HasGrades));

            // 3. Run Deep Analysis (Optimized)
            Analysis = CalculateStudentAnalysis(enrollments, payments);
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"فشل تحميل ملف المتدرب: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
            try { _loadSemaphore.Release(); } catch (Exception ex) { Serilog.Log.Error(ex, "StudentProfileViewModel: Failed to release load semaphore"); }
        }
    }

    [RelayCommand(CanExecute = nameof(CanManageStudents))]
    public void EditStudent()
    {
        // Open Edit Dialog
        var factory = _serviceProvider.GetRequiredService<Func<Func<Task>, Student?, StudentFormViewModel>>();
        var vm = factory(async () => await LoadProfileAsync(), Student);
        
        // Show dialog logic (assuming View-first or DialogService can show generic VMs)
        // For now, using a simple window helper or existing pattern
        // The pattern seems to be Navigation or DialogService based on previous files.
        // Let's assume we use the MessageBus to request a dialog or navigation.
        
        // MVP: Simple Window
        _dialogService.ShowDialog(vm);
    }

    [RelayCommand(CanExecute = nameof(CanManageEnrollments))]
    public void EnrollInNewCourse()
    {
        try
        {
            // Resolve EnrollmentViewModel directly using DI
            var vm = _serviceProvider.GetRequiredService<EnrollmentViewModel>();
            
            // Pre-select current student
            vm.PreSelectStudent(Student);
            
            // Set Return path if needed (Optional, but good UX)
            vm.ReturnToDetailsForStudentId = Student.Id;

            // Navigate
            WeakReferenceMessenger.Default.Send(new NavigationMessage(vm));
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ في فتح صفحة الاشتراك: {ex.Message}");
        }
    }

    [RelayCommand]
    public void OpenWhatsApp()
    {
        var factory = _serviceProvider.GetRequiredService<Func<Student, SendWhatsAppViewModel>>();
        var vm = factory(Student);
        var view = _serviceProvider.GetRequiredService<Views.SendWhatsAppDialog>();
        view.DataContext = vm;
        
        vm.CloseAction = () => view.Close();
        
        view.Owner = System.Windows.Application.Current.MainWindow;
        view.ShowDialog();
    }

    [RelayCommand]
    public async Task GoToCourse(ProfileEnrollmentSummary enrollmentVm)
    {
        if (enrollmentVm == null || Student == null || enrollmentVm.Enrollment == null) return;
        
        try
        {
            var vm = _serviceProvider.GetRequiredService<InstallmentPaymentViewModel>();
            
            // 1. Tell it to filter to just this course
            vm.FilterByCourse(enrollmentVm.Enrollment.CourseId);
            
            // 2. Pre-select Student for Payment, which will also fetch installments for this student & course
            await vm.PreSelectStudentAsync(Student);
            
            WeakReferenceMessenger.Default.Send(new NavigationMessage(vm));
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"حدث خطأ أثناء الانتقال لصفحة الدفع: {ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanManageEnrollments))]
    public async Task EditGrade(ProfileEnrollmentSummary enrollmentVm)
    {
        if (enrollmentVm?.Enrollment == null) return;

        try
        {
            var viewModel = _gradeManagementViewModelFactory(enrollmentVm.Enrollment);
            var dialog = new Views.GradeManagementDialog { DataContext = viewModel };
            
            viewModel.CloseAction = () => dialog.Close();

            dialog.Owner = System.Windows.Application.Current.MainWindow;
            dialog.ShowDialog();
            
            // Refresh profile to show updated grades
            await LoadProfileAsync();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Error opening grade management");
            _dialogService.ShowError("حدث خطأ أثناء فتح نافذة إدارة الدرجات.");
        }
    }

    private StudentAnalysisResult CalculateStudentAnalysis(List<Enrollment> enrollments, List<Payment> payments)
    {
        var result = new StudentAnalysisResult();
        var allInstallments = enrollments.SelectMany(e => e.Installments).ToList();
        var paidInstallments = allInstallments.Where(i => i.IsPaid).ToList();
        
        // 1. Punctuality Score (Optimized O(N) with dictionary)
        if (paidInstallments.Any())
        {
            int onTimeCount = 0;
            double totalDelayDays = 0;
            int delayedCount = 0;

            var lastPaymentsByInstallment = payments
                .Where(p => !p.IsVoided && p.InstallmentId != null)
                .GroupBy(p => p.InstallmentId!.Value)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.PaymentDate).FirstOrDefault());

            foreach (var inst in paidInstallments)
            {
                if (lastPaymentsByInstallment.TryGetValue(inst.Id, out var lastPayment) && lastPayment != null)
                {
                    if (lastPayment.PaymentDate.Date <= inst.DueDate.Date)
                    {
                        onTimeCount++;
                    }
                    else
                    {
                        delayedCount++;
                        totalDelayDays += (lastPayment.PaymentDate.Date - inst.DueDate.Date).TotalDays;
                    }
                }
            }

            result.PunctualityScore = (double)onTimeCount / paidInstallments.Count * 100;
            result.AverageDelayDays = delayedCount > 0 ? totalDelayDays / delayedCount : 0;
        }

        // 2. Financial Health
        decimal totalRequired = enrollments.Sum(e => e.TotalRequiredPrice);
        decimal totalRemaining = enrollments.Sum(e => e.RemainingBalance);
        
        double healthBase = totalRequired > 0 ? (double)(1 - ((double)totalRemaining / (double)totalRequired)) * 100 : 100;
        result.FinancialHealthScore = (healthBase * 0.6) + (result.PunctualityScore * 0.4);

        // 3. Risk Level
        bool hasOverdue = enrollments.Any(e => e.HasOverdueInstallments);
        if (hasOverdue) result.RiskLevel = "مرتفع";
        else if (result.PunctualityScore < 70) result.RiskLevel = "متوسط";
        else result.RiskLevel = "منخفض";

        // 4. Loyalty & Ranking
        int monthsSinceReg = (int)(DateTime.Now - Student.RegistrationDate).TotalDays / 30;
        if (monthsSinceReg > 12) result.LoyaltyLevel = "بلاتيني";
        else if (monthsSinceReg > 6) result.LoyaltyLevel = "ذهبي";
        else if (monthsSinceReg > 2) result.LoyaltyLevel = "فضي";
        else result.LoyaltyLevel = "برونزي";

        // 5. Peer Ranking (Simulated based on loyalty/punctuality)
        if (result.PunctualityScore >= 95) result.PeerRanking = "أفضل 5% في الالتزام";
        else if (result.PunctualityScore >= 80) result.PeerRanking = "أفضل 20% في الالتزام";
        else result.PeerRanking = "ضمن الفئة المتوسطة";

        // 6. Smart Advice
        if (hasOverdue)
            result.SmartAdvice = "المتدرب متعثر حالياً. ننصح بالتواصل الودي معه لجدولة المتأخرات قبل تراكمها.";
        else if (result.AverageDelayDays > 5)
            result.SmartAdvice = $"لوحظ تأخر متوسط {result.AverageDelayDays:F0} أيام عن الموعد. يفضل إرسال تذكير قبل موعد القسط بـ 3 أيام.";
        else if (result.PunctualityScore > 90)
            result.SmartAdvice = "متدرب مثالي في السداد. يمكن تقديم عروض ترويجية له أو خصومات للتميز.";
        else
            result.SmartAdvice = "الالتزام المالي مستقر. استمر في المتابعة الدورية.";

        // 7. Achievements
        if (result.PunctualityScore == 100 && paidInstallments.Count >= 3)
            result.Achievements.Add("الملتزم الماسي 💎");
        if (OverallTotalPercentage >= 90)
            result.Achievements.Add("العبقري الأكاديمي 🎓");
        if (enrollments.Count >= 2)
            result.Achievements.Add("المتدرب الوفي 🤝");
        decimal totalAgreed = enrollments.Sum(e => e.TotalAgreedPrice);
        if (totalAgreed > 5000)
            result.Achievements.Add("كبار المتدربين ⭐");

        // 8. Radar Data (0 to 1)
        result.RadarFinance = result.FinancialHealthScore / 100;
        result.RadarAcademic = OverallTotalPercentage / 100;
        result.RadarLoyalty = Math.Min(monthsSinceReg / 12.0, 1.0);
        result.RadarPunctuality = result.PunctualityScore / 100;

        return result;
    }

    [RelayCommand(CanExecute = nameof(CanManagePayments))]
    public async Task VoidPayment(Payment payment)
    {
        if (payment == null || payment.IsVoided) return;

        var reason = _dialogService.AskForInput("يرجى إدخال سبب الإلغاء (إجباري):", "إلغاء عملية دفع");
        if (string.IsNullOrWhiteSpace(reason)) return;

        try
        {
            var result = await _paymentService.VoidPaymentAsync(payment.Id, reason);
            if (result.Success)
            {
                _dialogService.ShowInfo(result.Message);
                await LoadProfileAsync();
            }
            else
            {
                _dialogService.ShowError($"فشل الإلغاء: {result.Message}");
            }
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ أثناء الإلغاء: {ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanManagePayments))]
    public async Task RestorePayment(Payment payment)
    {
        if (payment == null || !payment.IsVoided) return;

        try
        {
            var result = await _paymentService.RestorePaymentAsync(payment.Id);
            if (result.Success)
            {
                _dialogService.ShowInfo(result.Message);
                await LoadProfileAsync();
            }
            else
            {
                _dialogService.ShowError($"فشل الاستعادة: {result.Message}");
            }
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ أثناء الاستعادة: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task PrintGrades()
    {
        if (!AllGrades.Any())
        {
            _dialogService.ShowWarning("لا توجد درجات مسجلة لطباعتها.");
            return;
        }

        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
        {
            try
            {
                string branchName = "مركز البيان للتدريب";
                try
                {
                    using var context = _contextFactory();
                    var branchId = _globalState.CurrentBranchId;
                    var branch = branchId.HasValue 
                        ? context.Branches.IgnoreQueryFilters().FirstOrDefault(b => b.Id == branchId.Value)
                        : context.Branches.IgnoreQueryFilters().FirstOrDefault();
                    branchName = branch?.Name ?? branchName;
                }
                catch (Exception ex) { Serilog.Log.Error(ex, "StudentProfileViewModel: Failed to load branch for document generation"); }

                var doc = new System.Windows.Documents.FlowDocument
                {
                    FlowDirection = System.Windows.FlowDirection.RightToLeft,
                    PagePadding = new System.Windows.Thickness(40, 30, 40, 30),
                    FontFamily = new System.Windows.Media.FontFamily("Segoe UI, Tahoma, Arial"),
                    ColumnWidth = double.MaxValue,
                    PageWidth = 850,
                    FontSize = 13
                };

                // ========== 1. HEADER ==========
                // Use a Table for header to guarantee RTL-correct column positioning
                var headerTable = new System.Windows.Documents.Table { Margin = new System.Windows.Thickness(0, 0, 0, 15) };
                headerTable.Columns.Add(new System.Windows.Documents.TableColumn { Width = new System.Windows.GridLength(200) }); // Right: Logo+Name
                headerTable.Columns.Add(new System.Windows.Documents.TableColumn { Width = new System.Windows.GridLength(420) }); // Middle: Title (fixed, not Star)
                headerTable.Columns.Add(new System.Windows.Documents.TableColumn { Width = new System.Windows.GridLength(150) }); // Left: Date

                var hdrGroup = new System.Windows.Documents.TableRowGroup();
                var hdrRow = new System.Windows.Documents.TableRow();

                // Right cell: Logo + Branch Name (Column 0 = rightmost in RTL)
                var rightPanel = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
                try
                {
                    var logo = new System.Windows.Controls.Image { Width = 55, Height = 55, Margin = new System.Windows.Thickness(0, 0, 8, 0) };
                    logo.Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/Images/brand_logo.jpg"));
                    logo.Stretch = System.Windows.Media.Stretch.Uniform;
                    rightPanel.Children.Add(logo);
                }
                catch (Exception ex) { Serilog.Log.Error(ex, "StudentProfileViewModel: Failed to load logo for document generation"); }
                var branchTextPanel = new System.Windows.Controls.StackPanel { VerticalAlignment = System.Windows.VerticalAlignment.Center };
                branchTextPanel.Children.Add(new System.Windows.Controls.TextBlock
                {
                    Text = branchName,
                    FontSize = 16,
                    FontWeight = System.Windows.FontWeights.Bold,
                    Foreground = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#1e3a5f"))
                });
                branchTextPanel.Children.Add(new System.Windows.Controls.TextBlock
                {
                    Text = "للتدريب والاستشارات التعليمية",
                    FontSize = 9,
                    Foreground = System.Windows.Media.Brushes.Gray
                });
                rightPanel.Children.Add(branchTextPanel);

                var rightCell = new System.Windows.Documents.TableCell(new System.Windows.Documents.BlockUIContainer(rightPanel));
                hdrRow.Cells.Add(rightCell);

                // Middle cell: Title
                var titleCell = new System.Windows.Documents.TableCell(new System.Windows.Documents.Paragraph(
                    new System.Windows.Documents.Bold(new System.Windows.Documents.Run("بيان درجات الطالب")))
                {
                    FontSize = 26,
                    TextAlignment = System.Windows.TextAlignment.Center,
                    Foreground = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#1e3a5f"))
                })
                { TextAlignment = System.Windows.TextAlignment.Center };
                hdrRow.Cells.Add(titleCell);

                // Left cell: Date info
                var dateInfoPara = new System.Windows.Documents.Paragraph
                {
                    TextAlignment = System.Windows.TextAlignment.Left,
                    FontSize = 10,
                    Foreground = System.Windows.Media.Brushes.DimGray
                };
                dateInfoPara.Inlines.Add(new System.Windows.Documents.Run($"تاريخ الطباعة:\n{DateTime.Now:yyyy/MM/dd HH:mm}"));
                hdrRow.Cells.Add(new System.Windows.Documents.TableCell(dateInfoPara) { TextAlignment = System.Windows.TextAlignment.Left });

                hdrGroup.Rows.Add(hdrRow);
                headerTable.RowGroups.Add(hdrGroup);
                doc.Blocks.Add(headerTable);

                // Horizontal separator
                doc.Blocks.Add(new System.Windows.Documents.Paragraph()
                {
                    BorderBrush = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#1e3a5f")),
                    BorderThickness = new System.Windows.Thickness(0, 3, 0, 0),
                    Margin = new System.Windows.Thickness(0, 0, 0, 20)
                });

                // ========== 2. STUDENT INFO BOX ==========
                var studentInfoGrid = new System.Windows.Controls.Grid
                {
                    Margin = new System.Windows.Thickness(0, 0, 0, 20),
                    Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#f0f4fa"))
                };
                studentInfoGrid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star) });
                studentInfoGrid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star) });
                studentInfoGrid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = System.Windows.GridLength.Auto });
                studentInfoGrid.Margin = new System.Windows.Thickness(0, 0, 0, 20);

                void AddInfoItem(string label, string value, int col, System.Windows.Media.Brush? valColor = null)
                {
                    var sp = new System.Windows.Controls.StackPanel { Margin = new System.Windows.Thickness(10, 12, 10, 12) };
                    sp.Children.Add(new System.Windows.Controls.TextBlock { Text = label, FontSize = 10, Foreground = System.Windows.Media.Brushes.Gray });
                    sp.Children.Add(new System.Windows.Controls.TextBlock { Text = value, FontSize = 14, FontWeight = System.Windows.FontWeights.Bold, Foreground = valColor ?? System.Windows.Media.Brushes.Black });
                    System.Windows.Controls.Grid.SetColumn(sp, col);
                    studentInfoGrid.Children.Add(sp);
                }

                AddInfoItem("اسم المتدرب", Student.Name, 0);
                AddInfoItem("كود المتدرب", Student.Code ?? "-", 1);
                AddInfoItem("التقدير العام",
                    $"{OverallTotalPercentage:F1}%", 2,
                    OverallTotalPercentage >= 75
                        ? new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#16a34a"))
                        : System.Windows.Media.Brushes.DarkRed);

                doc.Blocks.Add(new System.Windows.Documents.BlockUIContainer(studentInfoGrid));

                // ========== 3. GRADES TABLE ==========
                var table = new System.Windows.Documents.Table
                {
                    CellSpacing = 0,
                    Margin = new System.Windows.Thickness(0, 0, 0, 20)
                };

                // Column widths: Course(wide), Subject(wide), Grade, MaxGrade, Percent
                table.Columns.Add(new System.Windows.Documents.TableColumn { Width = new System.Windows.GridLength(220) }); // الدورة
                table.Columns.Add(new System.Windows.Documents.TableColumn { Width = new System.Windows.GridLength(160) }); // المادة
                table.Columns.Add(new System.Windows.Documents.TableColumn { Width = new System.Windows.GridLength(80) });  // الدرجة
                table.Columns.Add(new System.Windows.Documents.TableColumn { Width = new System.Windows.GridLength(80) });  // العظمى
                table.Columns.Add(new System.Windows.Documents.TableColumn { Width = new System.Windows.GridLength(80) });  // النسبة

                var rowGroup = new System.Windows.Documents.TableRowGroup();

                // Header row
                var headerColor = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#1e3a5f"));
                var headerRowGrades = new System.Windows.Documents.TableRow { Background = headerColor, Foreground = System.Windows.Media.Brushes.White };

                System.Windows.Documents.TableCell MakeHeaderCell(string text, bool center = false) =>
                    new System.Windows.Documents.TableCell(new System.Windows.Documents.Paragraph(
                        new System.Windows.Documents.Bold(new System.Windows.Documents.Run(text)))
                    { FontSize = 12, TextAlignment = center ? System.Windows.TextAlignment.Center : System.Windows.TextAlignment.Right })
                    { Padding = new System.Windows.Thickness(10, 8, 10, 8) };

                headerRowGrades.Cells.Add(MakeHeaderCell("الدورة التدريبية"));
                headerRowGrades.Cells.Add(MakeHeaderCell("المادة"));
                headerRowGrades.Cells.Add(MakeHeaderCell("الدرجة", true));
                headerRowGrades.Cells.Add(MakeHeaderCell("العظمى", true));
                headerRowGrades.Cells.Add(MakeHeaderCell("النسبة %", true));
                rowGroup.Rows.Add(headerRowGrades);

                // Data rows
                var altBg = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#f8fafc"));
                var borderBrush = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#e2e8f0"));

                System.Windows.Documents.TableCell MakeDataCell(string text, bool center = false, System.Windows.Media.Brush? fg = null, bool bold = false) =>
                    new System.Windows.Documents.TableCell(new System.Windows.Documents.Paragraph(
                        bold
                            ? (System.Windows.Documents.Inline)new System.Windows.Documents.Bold(new System.Windows.Documents.Run(text))
                            : new System.Windows.Documents.Run(text))
                    {
                        FontSize = 12,
                        TextAlignment = center ? System.Windows.TextAlignment.Center : System.Windows.TextAlignment.Right,
                        Foreground = fg ?? System.Windows.Media.Brushes.Black
                    })
                    { Padding = new System.Windows.Thickness(10, 7, 10, 7), BorderBrush = borderBrush, BorderThickness = new System.Windows.Thickness(0, 0, 0, 1) };

                int count = 0;
                string? lastCourseName = null;
                foreach (var enrSummary in Enrollments)
                {
                    if (enrSummary.Enrollment?.SubjectGrades == null || !enrSummary.Enrollment.SubjectGrades.Any()) continue;

                    foreach (var grade in enrSummary.Enrollment.SubjectGrades)
                    {
                        var row = new System.Windows.Documents.TableRow();
                        if (count % 2 == 1) row.Background = altBg;

                        // Show course name only on first row for that course
                        string courseDisplay = (enrSummary.CourseName == lastCourseName) ? "" : enrSummary.CourseName;
                        lastCourseName = enrSummary.CourseName;

                        row.Cells.Add(MakeDataCell(courseDisplay, false, null, courseDisplay != ""));
                        row.Cells.Add(MakeDataCell(grade.Subject?.Name ?? "-"));
                        row.Cells.Add(MakeDataCell(grade.GradeValue.ToString("N1"), true));
                        row.Cells.Add(MakeDataCell(grade.Subject?.MaxGrade.ToString("N0") ?? "0", true));

                        decimal pct = (grade.Subject != null && grade.Subject.MaxGrade > 0)
                            ? (grade.GradeValue / grade.Subject.MaxGrade) * 100 : 0;
                        var pctColor = pct >= 75
                            ? new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#16a34a"))
                            : pct >= 50 ? System.Windows.Media.Brushes.DarkOrange : System.Windows.Media.Brushes.DarkRed;
                        row.Cells.Add(MakeDataCell($"{pct:F1}%", true, pctColor, true));

                        rowGroup.Rows.Add(row);
                        count++;
                    }
                }

                table.RowGroups.Add(rowGroup);
                doc.Blocks.Add(table);

                // ========== 4. SUMMARY TOTAL ROW ==========
                var totalPara = new System.Windows.Documents.Paragraph
                {
                    TextAlignment = System.Windows.TextAlignment.Left,
                    Margin = new System.Windows.Thickness(0, 5, 0, 25),
                    Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#f0f4fa")),
                    Padding = new System.Windows.Thickness(10, 8, 10, 8)
                };
                totalPara.Inlines.Add(new System.Windows.Documents.Run("الإجمالي:  "));
                totalPara.Inlines.Add(new System.Windows.Documents.Bold(new System.Windows.Documents.Run($"{OverallTotalPercentage:F1}%"))
                {
                    FontSize = 16,
                    Foreground = OverallTotalPercentage >= 75
                        ? new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#16a34a"))
                        : System.Windows.Media.Brushes.DarkRed
                });
                doc.Blocks.Add(totalPara);

                // ========== 5. FOOTER ==========
                // Signature line
                var sigTable = new System.Windows.Documents.Table { Margin = new System.Windows.Thickness(0, 30, 0, 0) };
                sigTable.Columns.Add(new System.Windows.Documents.TableColumn { Width = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star) });
                sigTable.Columns.Add(new System.Windows.Documents.TableColumn { Width = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star) });
                var sigGroup = new System.Windows.Documents.TableRowGroup();
                var sigRow = new System.Windows.Documents.TableRow();
                sigRow.Cells.Add(new System.Windows.Documents.TableCell(new System.Windows.Documents.Paragraph(
                    new System.Windows.Documents.Run("توقيع المسؤول التعليمي:\n\n.........................."))
                { TextAlignment = System.Windows.TextAlignment.Center, FontSize = 11 }));
                sigRow.Cells.Add(new System.Windows.Documents.TableCell(new System.Windows.Documents.Paragraph(
                    new System.Windows.Documents.Run("ختم المركز:\n\n.........................."))
                { TextAlignment = System.Windows.TextAlignment.Center, FontSize = 11 }));
                sigGroup.Rows.Add(sigRow);
                sigTable.RowGroups.Add(sigGroup);
                doc.Blocks.Add(sigTable);

                doc.Blocks.Add(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("يعتمد هذا المستند كبيان رسمي صادر من المركز التعليمي المعتمد."))
                {
                    TextAlignment = System.Windows.TextAlignment.Center,
                    FontSize = 9,
                    Foreground = System.Windows.Media.Brushes.Gray,
                    Margin = new System.Windows.Thickness(0, 20, 0, 0)
                });

                var previewWindow = new CenterManagmentSystem.Views.ReceiptPreviewWindow();
                previewWindow.DocViewer.Document = doc;
                previewWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                _dialogService.ShowError($"حدث خطأ أثناء الطباعة: {ex.Message}");
            }
        });

    }

    [RelayCommand]
    public async Task ScanDocument()
    {
        if (Student == null) return;
        IsScanningOrImporting = true;
        try
        {
            string tempDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TempScan");
            string? scannedFile = null;
            string error = string.Empty;

            await Task.Run(() =>
            {
                scannedFile = _scannerService.Scan(tempDir, out error);
            });

            if (scannedFile == null)
            {
                if (!string.IsNullOrEmpty(error))
                {
                    _dialogService.ShowError(error);
                }
                return;
            }

            string userName = _globalState.CurrentUser?.Username ?? "System";
            int branchId = Student.BranchId;

            var doc = await _documentService.SaveDocumentAsync(
                Student.Id, 
                scannedFile, 
                SelectedDocumentType, 
                userName, 
                branchId
            );

            // Try to clean up temp file
            try { File.Delete(scannedFile); } catch (Exception ex) { Serilog.Log.Warning(ex, "StudentProfileViewModel: Failed to delete temp scanned file"); }

            _dialogService.ShowInfo($"تم حفظ المستند ({SelectedDocumentType}) بنجاح.");
            await LoadProfileAsync();
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"فشل حفظ الملف الممسوح ضوئياً: {ex.Message}");
        }
        finally
        {
            IsScanningOrImporting = false;
        }
    }

    [RelayCommand]
    public async Task ImportDocument()
    {
        if (Student == null) return;
        
        var openFileDialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "ملفات الصور والـ PDF (*.jpg, *.jpeg, *.png, *.pdf)|*.jpg;*.jpeg;*.png;*.pdf",
            Title = "اختر مستنداً لرفعه للطالب"
        };

        if (openFileDialog.ShowDialog() == true)
        {
            IsScanningOrImporting = true;
            try
            {
                string userName = _globalState.CurrentUser?.Username ?? "System";
                int branchId = Student.BranchId;

                await _documentService.SaveDocumentAsync(
                    Student.Id,
                    openFileDialog.FileName,
                    SelectedDocumentType,
                    userName,
                    branchId
                );

                _dialogService.ShowInfo($"تم استيراد المستند ({SelectedDocumentType}) بنجاح.");
                await LoadProfileAsync();
            }
            catch (Exception ex)
            {
                _dialogService.ShowError($"فشل استيراد المستند: {ex.Message}");
            }
            finally
            {
                IsScanningOrImporting = false;
            }
        }
    }

    [RelayCommand]
    public async Task DeleteDocument(StudentDocument doc)
    {
        if (doc == null) return;

        bool confirm = _dialogService.Confirm("هل أنت متأكد من رغبتك في حذف هذا المستند نهائياً؟", "تأكيد حذف مستند");
        if (!confirm) return;

        try
        {
            bool success = await _documentService.DeleteDocumentAsync(doc.Id);
            if (success)
            {
                _dialogService.ShowInfo("تم حذف المستند بنجاح.");
                await LoadProfileAsync();
            }
            else
            {
                _dialogService.ShowError("فشل حذف المستند. قد يكون غير موجود.");
            }
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ أثناء حذف المستند: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task RenameDocument(StudentDocument doc)
    {
        if (doc == null) return;

        string? newName = _dialogService.AskForInput(
            "أدخل الاسم أو التصنيف الجديد للمستند:", 
            "تعديل اسم المستند", 
            doc.DocumentType
        );

        if (string.IsNullOrWhiteSpace(newName)) return;

        try
        {
            using var context = _contextFactory();
            var dbDoc = await context.StudentDocuments.FindAsync(doc.Id);
            if (dbDoc != null)
            {
                dbDoc.DocumentType = newName.Trim();
                await context.SaveChangesAsync();
                
                _dialogService.ShowInfo("تم تعديل اسم المستند بنجاح.");
                await LoadProfileAsync();
            }
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ أثناء تعديل الاسم: {ex.Message}");
        }
    }

    [RelayCommand]
    public void OpenDocument(StudentDocument doc)
    {
        if (doc == null) return;

        try
        {
            string fullPath = _documentService.GetDocumentFullPath(doc);
            if (!File.Exists(fullPath))
            {
                _dialogService.ShowError("ملف المستند غير موجود على الجهاز. قد يكون تم نقله أو حذفه يدوياً.");
                return;
            }

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(fullPath)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"تعذر فتح الملف: {ex.Message}");
        }
    }

    [RelayCommand]
    public void PrintDocument(StudentDocument doc)
    {
        if (doc == null) return;

        try
        {
            string fullPath = _documentService.GetDocumentFullPath(doc);
            if (!File.Exists(fullPath))
            {
                _dialogService.ShowError("ملف المستند غير موجود على الجهاز.");
                return;
            }

            if (doc.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                _dialogService.ShowInfo("سيتم فتح ملف الـ PDF بقارئ المستندات الافتراضي لطباعته.");
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(fullPath)
                {
                    UseShellExecute = true
                });
            }
            else
            {
                var printDialog = new System.Windows.Controls.PrintDialog();
                if (printDialog.ShowDialog() == true)
                {
                    var bitmap = new System.Windows.Media.Imaging.BitmapImage(new Uri(fullPath));
                    var image = new System.Windows.Controls.Image 
                    { 
                        Source = bitmap, 
                        Stretch = System.Windows.Media.Stretch.Uniform 
                    };
                    
                    var border = new System.Windows.Controls.Border 
                    { 
                        Padding = new System.Windows.Thickness(20), 
                        Child = image 
                    };
                    
                    border.Measure(new System.Windows.Size(printDialog.PrintableAreaWidth, printDialog.PrintableAreaHeight));
                    border.Arrange(new System.Windows.Rect(new System.Windows.Point(0, 0), border.DesiredSize));
                    
                    printDialog.PrintVisual(border, $"مستند الطالب: {doc.DocumentType}");
                }
            }
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"فشل بدء الطباعة: {ex.Message}");
        }
    }
}

// Helper VM for the list
public class ProfileEnrollmentSummary
{
    public Enrollment Enrollment { get; }
    private readonly EnrollmentFinancialSummary _summary;
    public string CourseName => Enrollment.Course?.Name ?? "N/A";
    public DateTime EnrollmentDate => Enrollment.StartDate;
    
    public string Status => Enrollment.Status;
    
    public decimal Paid => _summary.TotalPaid;
    public decimal Remaining => _summary.RemainingBalance;
    public decimal TotalAgreedPrice => Enrollment.TotalAgreedPrice;
    public decimal TotalRequiredPrice => Enrollment.TotalRequiredPrice;
    
    public bool HasOverdueInstallments => Enrollment.Installments != null && Enrollment.Installments.Any(i => !i.IsPaid && i.DueDate.Date < DateTime.Today);
    
    public string OverdueAlertText
    {
        get
        {
            if (Enrollment.Installments == null) return string.Empty;
            var overdueInsts = Enrollment.Installments
                .Where(i => !i.IsPaid && i.DueDate.Date < DateTime.Today)
                .OrderBy(i => i.DueDate)
                .ToList();
            
            if (!overdueInsts.Any()) return string.Empty;
            
            var lines = new List<string>();
            foreach (var inst in overdueInsts)
            {
                var delay = (int)(DateTime.Today - inst.DueDate.Date).TotalDays;
                string instName = inst.IsDownPayment ? "المقدم" : $"القسط المستحق في {inst.DueDate:yyyy/MM/dd}";
                lines.Add($"- متأخر في '{instName}' بمقدار {delay} يوم");
            }
            return "تنبيه: توجد أقساط متأخرة:\n" + string.Join("\n", lines);
        }
    }
    
    public decimal DisplayRemaining => Math.Max(0, Remaining);
    public int PaidInstallments => _summary.Lines.Count(l => l.IsPaid);
    public int TotalInstallments => _summary.Lines.Count;

    public string InstallmentSummary => $"{PaidInstallments}/{TotalInstallments}";

    public decimal EarnedGradeTotal
    {
        get
        {
            if (Enrollment.SubjectGrades == null || !Enrollment.SubjectGrades.Any()) return 0;
            return Enrollment.SubjectGrades.Sum(g => g.GradeValue);
        }
    }

    public decimal MaxGradeTotal
    {
        get
        {
            if (Enrollment.SubjectGrades == null || !Enrollment.SubjectGrades.Any()) return 0;
            return Enrollment.SubjectGrades.Sum(g => g.Subject?.MaxGrade ?? 0);
        }
    }

    public string Grade
    {
        get
        {
            var max = MaxGradeTotal;
            if (max > 0)
            {
                var earned = EarnedGradeTotal;
                return $"{earned:0.##}/{max:0.##}";
            }

            return Enrollment.Grade ?? "-";
        }
    }
    
    public double CoursePercentage 
    {
        get
        {
            var earned = EarnedGradeTotal;
            var max = MaxGradeTotal;
            return max > 0 ? (double)((earned / max) * 100) : 0;
        }
    }

    public string GradeRatio => Enrollment.Grade ?? "-";

    public string? RestorationHistory => Enrollment.RestorationHistory;

    public ProfileEnrollmentSummary(Enrollment enrollment, IFinancialCalculator financialCalculator)
    {
        Enrollment = enrollment;
        _summary = financialCalculator.CalculateEnrollment(enrollment);
    }
}

public class StudentAnalysisResult
{
    public double PunctualityScore { get; set; } = 100;
    public double AverageDelayDays { get; set; }
    public double FinancialHealthScore { get; set; } = 100;
    public string RiskLevel { get; set; } = "منخفض";
    public string LoyaltyLevel { get; set; } = "برونزي";
    public string PeerRanking { get; set; } = "جاري التحليل...";
    public string SmartAdvice { get; set; } = "لا توجد نصائح حالية.";
    public List<string> Achievements { get; set; } = new();
    
    // UI Radar Metrics
    public double RadarFinance { get; set; }
    public double RadarAcademic { get; set; }
    public double RadarLoyalty { get; set; }
    public double RadarPunctuality { get; set; }
}

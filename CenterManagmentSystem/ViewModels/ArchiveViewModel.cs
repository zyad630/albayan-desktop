using System.Collections.ObjectModel;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using CenterManagmentSystem.Data;
using Microsoft.EntityFrameworkCore;
using System.Windows;

namespace CenterManagmentSystem.ViewModels
{
    public partial class ArchiveViewModel : ObservableObject, IDisposable
    {
        private readonly AppDbContext _context;
        private readonly IDialogService _dialogService;
        private readonly IGlobalState _globalState;

        private readonly IEnrollmentService _enrollmentService;
        private readonly ICourseService _courseService;

        [ObservableProperty]
        private ObservableCollection<Course> _archivedCourses = new();

        // New: Archived Enrollments (Withdrawn Students)
        [ObservableProperty]
        private ObservableCollection<Enrollment> _withdrawnEnrollments = new();

        [ObservableProperty]
        private ObservableCollection<Course> _availableCourses = new();

        [ObservableProperty]
        private Course? _selectedCourseForWithdrawn;

        [ObservableProperty]
        private bool _isLoading;

        public bool IsConnected => _globalState.IsConnected;
        public bool CanManageCourses => _globalState.CurrentUser?.CanManageCourses == true;
        public bool CanManageEnrollments => _globalState.CurrentUser?.CanManageEnrollments == true;

        public ArchiveViewModel(AppDbContext context, IDialogService dialogService, IGlobalState globalState, IEnrollmentService enrollmentService, ICourseService courseService)
        {
            _context = context;
            _dialogService = dialogService;
            _globalState = globalState;
            _enrollmentService = enrollmentService;
            _courseService = courseService;

            _globalStateChangedHandler = (s, e) =>
            {
                if (e.PropertyName == nameof(IGlobalState.IsConnected) || e.PropertyName == nameof(IGlobalState.CurrentUser))
                {
                    OnPropertyChanged(nameof(IsConnected));
                    OnPropertyChanged(nameof(CanManageCourses));
                    OnPropertyChanged(nameof(CanManageEnrollments));

                    RestoreEnrollmentCommand.NotifyCanExecuteChanged();
                    RestoreCommand.NotifyCanExecuteChanged();
                    PermanentDeleteCommand.NotifyCanExecuteChanged();
                }
            };

            if (_globalState is System.ComponentModel.INotifyPropertyChanged npc)
            {
                npc.PropertyChanged += _globalStateChangedHandler;
            }

            // AUTO REFRESH MESSAGING
            WeakReferenceMessenger.Default.Register<CourseChangedMessage>(this, (r, m) =>
            {
                _ = Application.Current.Dispatcher.InvokeAsync(LoadDataAsync);
            });

            _ = LoadDataAsync();
        }

        private readonly System.ComponentModel.PropertyChangedEventHandler _globalStateChangedHandler;

        public void Dispose()
        {
            WeakReferenceMessenger.Default.UnregisterAll(this);
            if (_globalState is System.ComponentModel.INotifyPropertyChanged npc)
            {
                npc.PropertyChanged -= _globalStateChangedHandler;
            }
        }

        private bool CanRestoreEnrollment(Enrollment? enrollment)
        {
            return !IsLoading && CanManageEnrollments && enrollment != null;
        }

        private bool CanRestoreCourse(Course? course)
        {
            return !IsLoading && IsConnected && CanManageCourses && course != null;
        }

        private bool CanPermanentDeleteCourse(Course? course)
        {
            return !IsLoading && IsConnected && CanManageCourses && course != null;
        }

        public async Task LoadDataAsync()
        {
            IsLoading = true;
            try
            {
                // Tab 1: Archived Courses
                var list = await _context.Courses
                    .AsNoTracking()
                    .Where(c => c.IsArchived)
                    .OrderBy(c => c.Name)
                    .ToListAsync();
                
                // Tab 2: Available Courses (to filter withdrawn students)
                var courses = await _courseService.GetAllAsync(); // Gets active courses

                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    ArchivedCourses = new ObservableCollection<Course>(list);
                    AvailableCourses = new ObservableCollection<Course>(courses);
                    
                    if (courses.Any() && SelectedCourseForWithdrawn == null)
                    {
                         SelectedCourseForWithdrawn = courses.First();
                    }
                });
            }
            catch (Exception ex)
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    _dialogService.ShowError("فشل تحميل الأرشيف: " + ex.Message);
                });
            }
            finally
            {
                IsLoading = false;
            }
        }

        async partial void OnSelectedCourseForWithdrawnChanged(Course? value)
        {
            if (value != null)
            {
                await LoadWithdrawnStudentsAsync(value.Id);
            }
        }

        private async Task LoadWithdrawnStudentsAsync(int courseId)
        {
            IsLoading = true;
            try 
            {
                var enrollments = await _enrollmentService.GetArchivedByCourseAsync(courseId);
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    WithdrawnEnrollments = new ObservableCollection<Enrollment>(enrollments);
                });
            }
            catch(Exception ex) 
            {
                 _dialogService.ShowError("فشل تحميل الطلاب المنسحبين: " + ex.Message);
            }
            finally { IsLoading = false; }
        }

        [RelayCommand(CanExecute = nameof(CanRestoreEnrollment))]
        public async Task RestoreEnrollment(Enrollment enrollment)
        {
             if (enrollment == null) return;

            var result = System.Windows.MessageBox.Show(
                $"هل تريد استعادة اشتراك الطالب '{enrollment.Student?.Name}'؟\nسيتم إعادته إلى قائمة الطلاب النشطين في هذه الدورة.",
                "تأكيد الاستعادة",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Question);

            if (result != System.Windows.MessageBoxResult.Yes) return;

             try
             {
                 await _enrollmentService.RestoreEnrollmentAsync(enrollment.Id);
                 WithdrawnEnrollments.Remove(enrollment);
                 WeakReferenceMessenger.Default.Send(new EnrollmentChangedMessage());
                 _dialogService.ShowInfo("تمت استعادة الطالب بنجاح.");
             }
             catch (Exception ex)
             {
                 _dialogService.ShowError(ex.Message);
             }
        }

        [RelayCommand(CanExecute = nameof(CanRestoreEnrollment))]
        public async Task DeleteWithdrawnEnrollment(Enrollment enrollment)
        {
            if (enrollment == null) return;
            
            var result = System.Windows.MessageBox.Show(
                $"هل أنت متأكد من حذف اشتراك المتدرب '{enrollment.Student?.Name}' نهائياً من هذه الدورة؟\n\nتحذير: هذا الإجراء سيحذف كافة سجلات الدفع والأقساط الخاصة بهذا الاشتراك ولن يظهر في كشوفات هذه الدورة مرة أخرى. (لن يتم حذف المتدرب من البرنامج نهائياً، فقط من هذه الدورة).",
                "تأكيد الحذف النهائي",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning);

            if (result != System.Windows.MessageBoxResult.Yes) return;

            try
            {
                IsLoading = true;
                await _enrollmentService.DeleteEnrollmentPermanentlyAsync(enrollment.Id);
                WithdrawnEnrollments.Remove(enrollment);
                _dialogService.ShowInfo("تم حذف بيانات الاشتراك نهائياً من النظام.");
            }
            catch (Exception ex)
            {
                _dialogService.ShowError(ex.Message);
            }
            finally { IsLoading = false; }
        }

        [RelayCommand(CanExecute = nameof(CanRestoreCourse))]
        public async Task Restore(Course course)
        {
            if (course == null) return;

            var result = System.Windows.MessageBox.Show(
                $"هل تريد استعادة الدورة '{course.Name}'؟",
                "تأكيد الاستعادة",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Question);

            if (result != System.Windows.MessageBoxResult.Yes) return;

            try
            {
                // Re-attach if needed or just fetch fresh
                var item = await _context.Courses.IgnoreQueryFilters().FirstOrDefaultAsync(c => c.Id == course.Id);
                if (item != null)
                {
                    item.IsArchived = false;
                    _context.Courses.Update(item);
                    await _context.SaveChangesAsync();
                    
                    ArchivedCourses.Remove(course);
                    WeakReferenceMessenger.Default.Send(new CourseChangedMessage());
                    _dialogService.ShowInfo("تمت الاستعادة بنجاح. ستظهر الدورة الآن في القائمة الرئيسية.");
                }
            }
            catch (Exception ex)
            {
                _dialogService.ShowError("فشل استعادة الدورة: " + ex.Message);
            }
        }

        [RelayCommand(CanExecute = nameof(CanPermanentDeleteCourse))]
        public async Task PermanentDelete(Course course)
        {
            if (course == null) return;

            // 1. Initial Warning
            var result = System.Windows.MessageBox.Show(
                $"تحذير نهائي:\nهل أنت متأكد من حذف الدورة '{course.Name}' نهائياً من البرنامج؟\n\nلا يمكن التراجع عن هذه العملية وسيتم حذف سجلات هذه الدورة فقط إذا لم يكن لها أي مشتركين.",
                "تأكيد الحذف النهائي",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Stop);

            if (result != System.Windows.MessageBoxResult.Yes) return;

            try
            {
                // 2. Safety Check: Check if there are ANY enrollments for this course
                var enrollmentsQuery = _context.Enrollments
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(e => e.CourseId == course.Id);

                if (_globalState.CurrentBranchId.HasValue)
                {
                    enrollmentsQuery = enrollmentsQuery.Where(e => e.BranchId == _globalState.CurrentBranchId.Value);
                }

                bool hasEnrollments = await enrollmentsQuery.AnyAsync();
                
                if (hasEnrollments)
                {
                    _dialogService.ShowError($"عذراً، لا يمكن حذف الدورة ({course.Name}) نهائياً لوجود متدربين مسجلين بها سابقاً.\n\nمن أجل سلامة التقارير المالية، يفضل إبقاء الدورات القديمة في الأرشيف.");
                    return;
                }

                // 3. Perform Hard Delete
                var item = await _context.Courses.IgnoreQueryFilters().FirstOrDefaultAsync(c => c.Id == course.Id);
                if (item != null)
                {
                    _context.Courses.Remove(item);
                    await _context.SaveChangesAsync();
                    
                    ArchivedCourses.Remove(course);
                    _dialogService.ShowInfo("تم حذف الدورة نهائياً من سجلات البرنامج.");
                }
            }
            catch (Exception ex)
            {
                _dialogService.ShowError("خطأ أثناء الحذف النهائي: " + ex.Message);
            }
        }
    }
}

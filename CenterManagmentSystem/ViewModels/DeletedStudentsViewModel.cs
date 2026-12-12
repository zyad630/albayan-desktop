using System.Collections.ObjectModel;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace CenterManagmentSystem.ViewModels;

public partial class DeletedStudentsViewModel : ObservableObject, IDisposable
{
    private readonly IStudentService _studentService;
    private readonly IDialogService _dialogService;
    private readonly IGlobalState _globalState;

    [ObservableProperty]
    private ObservableCollection<Student> _deletedStudents = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ViewDetailsCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    [NotifyCanExecuteChangedFor(nameof(PermanentDeleteCommand))]
    private bool _isLoading;

    private readonly IServiceProvider _serviceProvider;
    private readonly System.ComponentModel.PropertyChangedEventHandler? _globalStateChangedHandler;

    public DeletedStudentsViewModel(IStudentService studentService, IDialogService dialogService, IGlobalState globalState, IServiceProvider serviceProvider)
    {
        _studentService = studentService;
        _dialogService = dialogService;
        _globalState = globalState;
        _serviceProvider = serviceProvider;

        _globalStateChangedHandler = (s, e) =>
        {
            if (e.PropertyName == nameof(IGlobalState.IsConnected) || e.PropertyName == nameof(IGlobalState.CurrentUser))
            {
                OnPropertyChanged(nameof(IsConnected));
                OnPropertyChanged(nameof(CanManageStudents));
                OnPropertyChanged(nameof(IsAdmin));

                ViewDetailsCommand.NotifyCanExecuteChanged();
                RestoreCommand.NotifyCanExecuteChanged();
                PermanentDeleteCommand.NotifyCanExecuteChanged();
            }
        };

        if (_globalState is System.ComponentModel.INotifyPropertyChanged npc)
        {
            npc.PropertyChanged += _globalStateChangedHandler;
        }

        _ = LoadAsync();
    }

    public bool IsConnected => _globalState.IsConnected;
    public bool CanManageStudents => _globalState.CurrentUser?.CanManageStudents == true;
    public bool IsAdmin => _globalState.IsAdmin;

    public void Dispose()
    {
        if (_globalState is System.ComponentModel.INotifyPropertyChanged npc && _globalStateChangedHandler != null)
        {
            npc.PropertyChanged -= _globalStateChangedHandler;
        }
    }

    private bool CanViewDetails(Student? student)
    {
        return !IsLoading && CanManageStudents && student != null;
    }

    private bool CanRestore(Student? student)
    {
        return !IsLoading && IsAdmin && student != null;
    }

    private bool CanPermanentDelete(Student? student)
    {
        return !IsLoading && IsAdmin && student != null;
    }

    [RelayCommand(CanExecute = nameof(CanViewDetails))]
    public void ViewDetails(Student student)
    {
        if (student == null) return;
        
        // We use the factory to create a detail view for the deleted student
        // Note: The detail view might need to handle 'IsDeleted' status visually if desired
        var parentVm = _serviceProvider.GetRequiredService<StudentListViewModel>();
        var detailVm = _serviceProvider
            .GetRequiredService<Func<Student, ObservableObject, StudentDetailViewModel>>()
            (student, parentVm);
        WeakReferenceMessenger.Default.Send(new NavigationMessage(detailVm));
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        try
        {
            var list = await _studentService.GetDeletedAsync();
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                DeletedStudents = new ObservableCollection<Student>(list);
            });
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"فشل تحميل سلة المحذوفات: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRestore))]
    public async Task Restore(Student student)
    {
        if (student == null) return;

        if (_dialogService.Confirm($"هل تريد استعادة الطالب '{student.Name}' (كود: {student.Code})؟", "تأكيد الاستعادة"))
        {
            try
            {
                await _studentService.RestoreAsync(student.Id);
                DeletedStudents.Remove(student);
                WeakReferenceMessenger.Default.Send(new StudentChangedMessage());
                _dialogService.ShowInfo("تمت الاستعادة بنجاح.");
            }
            catch (Exception ex)
            {
                _dialogService.ShowError(ex.Message);
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanPermanentDelete))]
    public async Task PermanentDelete(Student student)
    {
        if (student == null) return;

        // Check if student has money or payments
        bool hasFinancials = await _studentService.HasFinancialRecordsAsync(student.Id);
        
        string message = hasFinancials 
            ? $"تنبيه هام جداً: الطالب '{student.Name}' لديه سجلات مالية ومدفوعات مسجلة (فواتير/أقساط).\n\nهل أنت متأكد من حذفه نهائياً؟ سيتم مسح كافة سجلاته المالية أيضاً ولن تتمكن من استعادتها أبداً."
            : $"تحذير: هل تريد حذف الطالب '{student.Name}' (كود: {student.Code}) نهائياً؟\n\nهذا الإجراء لا يمكن التراجع عنه وسيتم مسح كافة البيانات المرتبطة به.";

        var confirm = _dialogService.Confirm(message, "تأكيد الحذف الشامل والنهائي");

        if (!confirm) return;

        try
        {
            IsLoading = true;
            await _studentService.PermanentDeleteAsync(student.Id);
            DeletedStudents.Remove(student);
            WeakReferenceMessenger.Default.Send(new StudentChangedMessage());
            _dialogService.ShowInfo("تم الحذف النهائي وكافة السجلات المرتبطة بنجاح.");
        }
        catch (Exception ex)
        {
            _dialogService.ShowError(ex.Message);
        }
        finally
        {
            IsLoading = false;
        }
    }
}

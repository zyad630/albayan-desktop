using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Data;
using Microsoft.EntityFrameworkCore;
using CenterManagmentSystem.Services;

namespace CenterManagmentSystem.ViewModels;

public partial class MessageTemplateManagementViewModel : ObservableObject
{
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IDialogService _dialogService;

    [ObservableProperty]
    private ObservableCollection<MessageTemplate> _templates = new();

    [ObservableProperty]
    private MessageTemplate? _selectedTemplate;

    [ObservableProperty]
    private string _newName = string.Empty;

    [ObservableProperty]
    private string _newAlias = string.Empty;

    [ObservableProperty]
    private string _newContent = string.Empty;

    [ObservableProperty]
    private string _newCategory = "General";

    [ObservableProperty]
    private bool _isBusy;

    public MessageTemplateManagementViewModel(Func<AppDbContext> contextFactory, IDialogService dialogService)
    {
        _contextFactory = contextFactory;
        _dialogService = dialogService;
        _ = LoadTemplatesAsync();
    }

    [RelayCommand]
    public async Task LoadTemplatesAsync()
    {
        IsBusy = true;
        try
        {
            using var context = _contextFactory();
            var items = await context.MessageTemplates.AsNoTracking().ToListAsync();
            Templates = new ObservableCollection<MessageTemplate>(items);
            SelectedTemplate = null;
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ في تحميل القوالب: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public void SelectNewTemplate()
    {
        SelectedTemplate = new MessageTemplate
        {
            Name = "custom_" + Guid.NewGuid().ToString("N").Substring(0, 8),
            Alias = "قالب جديد",
            Content = string.Empty,
            Category = "General",
            LanguageCode = "ar"
        };
    }

    [RelayCommand]
    public void InsertPlaceholder(string placeholder)
    {
        if (SelectedTemplate == null) return;
        SelectedTemplate.Content += placeholder;
    }

    [RelayCommand]
    public async Task AddTemplateAsync()
    {
        if (string.IsNullOrWhiteSpace(NewAlias) || string.IsNullOrWhiteSpace(NewContent))
        {
            _dialogService.ShowError("يرجى إدخال اسم القالب ومحتواه.");
            return;
        }

        IsBusy = true;
        try
        {
            using var context = _contextFactory();
            var template = new MessageTemplate
            {
                Name = string.IsNullOrWhiteSpace(NewName) ? "custom_" + Guid.NewGuid().ToString("N").Substring(0, 8) : NewName,
                Alias = NewAlias,
                Content = NewContent,
                Category = NewCategory,
                LanguageCode = "ar"
            };

            context.MessageTemplates.Add(template);
            await context.SaveChangesAsync();

            Templates.Add(template);
            
            // Clear inputs
            NewName = string.Empty;
            NewAlias = string.Empty;
            NewContent = string.Empty;
            
            _dialogService.ShowInfo("تم إضافة القالب بنجاح.");
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ في حفظ القالب: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task UpdateTemplateAsync()
    {
        if (SelectedTemplate == null) return;

        if (string.IsNullOrWhiteSpace(SelectedTemplate.Alias) || string.IsNullOrWhiteSpace(SelectedTemplate.Content))
        {
            _dialogService.ShowError("يرجى إكمال بيانات القالب.");
            return;
        }

        IsBusy = true;
        try
        {
            using var context = _contextFactory();
            
            if (SelectedTemplate.Id == 0)
            {
                // It's a new template being added via the editor
                context.MessageTemplates.Add(SelectedTemplate);
                await context.SaveChangesAsync();
                Templates.Add(SelectedTemplate);
                _dialogService.ShowInfo("تم إضافة القالب بنجاح.");
            }
            else 
            {
                var dbItem = await context.MessageTemplates.FindAsync(SelectedTemplate.Id);
                if (dbItem != null)
                {
                    dbItem.Alias = SelectedTemplate.Alias;
                    dbItem.Content = SelectedTemplate.Content;
                    dbItem.Category = SelectedTemplate.Category;
                    dbItem.Name = SelectedTemplate.Name;
                    
                    await context.SaveChangesAsync();
                    _dialogService.ShowInfo("تم تحديث القالب بنجاح.");
                }
            }
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ في العمليّة: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task DeleteTemplateAsync(MessageTemplate template)
    {
        if (template == null) return;

        if (!_dialogService.Confirm($"هل أنت متأكد من حذف قالب '{template.Alias}'؟"))
            return;

        IsBusy = true;
        try
        {
            using var context = _contextFactory();
            var dbItem = await context.MessageTemplates.FindAsync(template.Id);
            if (dbItem != null)
            {
                context.MessageTemplates.Remove(dbItem);
                await context.SaveChangesAsync();
                Templates.Remove(template);
            }
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ في حذف القالب: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }
}

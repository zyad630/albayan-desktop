using CommunityToolkit.Mvvm.ComponentModel;

namespace CenterManagmentSystem.ViewModels;

public abstract partial class PagedViewModel : ObservableObject
{
    [ObservableProperty]
    private int pageSize = 200;

    [ObservableProperty]
    private int currentPage = 1;

    [ObservableProperty]
    private int totalItems;

    public int TotalPages => PageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling((double)TotalItems / PageSize));

    public int Skip => Math.Max(0, (CurrentPage - 1) * PageSize);

    public bool HasPreviousPage => CurrentPage > 1;

    public bool HasNextPage => CurrentPage < TotalPages;

    public void ResetPaging()
    {
        CurrentPage = 1;
        OnPropertyChanged(nameof(Skip));
        OnPropertyChanged(nameof(TotalPages));
        OnPropertyChanged(nameof(HasPreviousPage));
        OnPropertyChanged(nameof(HasNextPage));
    }

    public bool TrySetPage(int page)
    {
        var newPage = Math.Clamp(page, 1, TotalPages);
        if (newPage == CurrentPage) return false;

        CurrentPage = newPage;
        OnPropertyChanged(nameof(Skip));
        OnPropertyChanged(nameof(HasPreviousPage));
        OnPropertyChanged(nameof(HasNextPage));
        return true;
    }

    public bool TryNextPage() => TrySetPage(CurrentPage + 1);

    public bool TryPreviousPage() => TrySetPage(CurrentPage - 1);

    partial void OnPageSizeChanged(int value)
    {
        if (value <= 0) PageSize = 200;
        ResetPaging();
    }

    partial void OnCurrentPageChanged(int value)
    {
        if (value < 1) CurrentPage = 1;
        OnPropertyChanged(nameof(Skip));
        OnPropertyChanged(nameof(HasPreviousPage));
        OnPropertyChanged(nameof(HasNextPage));
    }

    partial void OnTotalItemsChanged(int value)
    {
        OnPropertyChanged(nameof(TotalPages));
        OnPropertyChanged(nameof(HasPreviousPage));
        OnPropertyChanged(nameof(HasNextPage));
    }
}

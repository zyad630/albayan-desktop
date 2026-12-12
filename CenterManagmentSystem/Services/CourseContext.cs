using CenterManagmentSystem.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CenterManagmentSystem.Services;

public partial class CourseContext : ObservableObject, ICourseContext
{
    [ObservableProperty]
    private Course? _currentCourse;

    public event EventHandler<CourseChangedEventArgs>? CourseChanged;

    private CancellationTokenSource? _courseChangedCts;

    public void SetCurrentCourse(Course? course)
    {
        var currentId = CurrentCourse?.Id;
        var nextId = course?.Id;

        if (currentId != nextId)
        {
            CurrentCourse = course;

            // Debounce event emission to prevent multiple heavy reloads when user switches tabs quickly.
            _courseChangedCts?.Cancel();
            _courseChangedCts?.Dispose();
            _courseChangedCts = new CancellationTokenSource();
            var token = _courseChangedCts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(150, token);
                    if (token.IsCancellationRequested) return;

                    var handler = CourseChanged;
                    if (handler == null) return;

                    if (System.Windows.Application.Current?.Dispatcher != null)
                    {
                        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                        {
                            handler.Invoke(this, new CourseChangedEventArgs(course));
                        });
                    }
                    else
                    {
                        handler.Invoke(this, new CourseChangedEventArgs(course));
                    }
                }
                catch (TaskCanceledException)
                {
                }
            }, token);
        }
    }
}

using CenterManagmentSystem.Models;

namespace CenterManagmentSystem.Services;

public class CourseChangedEventArgs : EventArgs
{
    public Course? NewCourse { get; }
    public CourseChangedEventArgs(Course? newCourse) => NewCourse = newCourse;
}

public interface ICourseContext
{
    Course? CurrentCourse { get; }
    void SetCurrentCourse(Course? course);
    event EventHandler<CourseChangedEventArgs> CourseChanged;
}

using System;
using System.Globalization;
using Xunit;
using CenterManagmentSystem.Converters;
using CenterManagmentSystem.Models;

namespace CenterManagmentSystem.Tests;

public class ConvertersTests
{
    [Fact]
    public void SyncItemDetailConverter_ShouldReturnFriendlyDescription_ForStudentCreate()
    {
        // Arrange
        var converter = new SyncItemDetailConverter();
        var item = new SyncQueueItem
        {
            EntityType = "Student",
            ActionType = "Create",
            PayloadJson = "{\"Name\":\"أحمد محمد\",\"Code\":\"101\"}"
        };

        // Act
        var result = converter.Convert(item, typeof(string), null, CultureInfo.InvariantCulture);

        // Assert
        Assert.Equal("إضافة الطالب: أحمد محمد (كود: 101)", result);
    }

    [Fact]
    public void SyncItemDetailConverter_ShouldReturnFriendlyDescription_ForPaymentCreate()
    {
        // Arrange
        var converter = new SyncItemDetailConverter();
        var item = new SyncQueueItem
        {
            EntityType = "Payment",
            ActionType = "Create",
            PayloadJson = "{\"Amount\":250.00,\"ReceiptNumber\":\"REC-001\"}"
        };

        // Act
        var result = converter.Convert(item, typeof(string), null, CultureInfo.InvariantCulture);

        // Assert
        Assert.Equal("دفع قسط بقيمة 250.00 ج.م (إيصال: REC-001)", result);
    }

    [Fact]
    public void SyncItemDetailConverter_ShouldFallback_OnInvalidJson()
    {
        // Arrange
        var converter = new SyncItemDetailConverter();
        var item = new SyncQueueItem
        {
            EntityType = "Student",
            ActionType = "Create",
            PayloadJson = "invalid json content"
        };

        // Act
        var result = converter.Convert(item, typeof(string), null, CultureInfo.InvariantCulture);

        // Assert
        Assert.Equal("عملية Create على Student", result);
    }

    [Fact]
    public void SyncItemDetailConverter_ShouldFallback_OnNullOrEmpty()
    {
        // Arrange
        var converter = new SyncItemDetailConverter();
        var item = new SyncQueueItem
        {
            EntityType = "Enrollment",
            ActionType = "Delete",
            PayloadJson = ""
        };

        // Act
        var result = converter.Convert(item, typeof(string), null, CultureInfo.InvariantCulture);

        // Assert
        Assert.Equal("Delete Enrollment", result);
    }
}

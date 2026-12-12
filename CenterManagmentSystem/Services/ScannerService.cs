using System;
using System.IO;
using System.Runtime.InteropServices;

namespace CenterManagmentSystem.Services;

public class ScannerService
{
    public string? Scan(string outputDirectory, out string error)
    {
        error = string.Empty;
        try
        {
            if (!Directory.Exists(outputDirectory))
            {
                Directory.CreateDirectory(outputDirectory);
            }

            // Retrieve COM types dynamically to avoid compile-time dependencies on wiaaut.dll
            Type? commonDialogType = Type.GetTypeFromProgID("WIA.CommonDialog");
            if (commonDialogType == null)
            {
                error = "خدمة WIA (Windows Image Acquisition) غير متوفرة على هذا النظام. تأكد من استخدام نظام Windows وتفعيل الخدمة.";
                return null;
            }

            object? commonDialog = Activator.CreateInstance(commonDialogType);
            if (commonDialog == null)
            {
                error = "تعذر تشغيل واجهة المسح الضوئي (CommonDialog).";
                return null;
            }

            // ShowAcquireImage arguments:
            // DeviceType = 1 (ScannerDeviceType)
            // Intent = 1 (ColorIntent)
            // Bias = 1 (MinimizeSize)
            // FormatID = JPEG
            // AlwaysSelectDevice = false
            // UseCommonUI = true
            // CancelError = false
            object? imageFile = commonDialogType.InvokeMember(
                "ShowAcquireImage",
                System.Reflection.BindingFlags.InvokeMethod,
                null,
                commonDialog,
                new object[] {
                    1, // ScannerDeviceType
                    1, // ColorIntent
                    1, // MinimizeSize (grants high compression JPEG)
                    "{B96B3CAE-0728-11D3-9D7B-0000F81EF32E}", // wiaFormatJPEG
                    false, // AlwaysSelectDevice
                    true, // UseCommonUI
                    false // CancelError
                }
            );

            if (imageFile == null)
            {
                error = "تم إلغاء عملية المسح الضوئي أو لم يتم اختيار جهاز.";
                return null;
            }

            // Save file
            string fileName = $"scan_{Guid.NewGuid():N}_{DateTime.Now:yyyyMMddHHmmss}.jpg";
            string fullPath = Path.Combine(outputDirectory, fileName);

            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }

            Type imageFileType = imageFile.GetType();
            imageFileType.InvokeMember(
                "SaveFile",
                System.Reflection.BindingFlags.InvokeMethod,
                null,
                imageFile,
                new object[] { fullPath }
            );

            return fullPath;
        }
        catch (System.Reflection.TargetInvocationException invEx)
        {
            var inner = invEx.InnerException ?? invEx;
            if (inner is COMException comEx)
            {
                uint errorCode = (uint)comEx.ErrorCode;
                if (errorCode == 0x80210064)
                {
                    error = "تم إلغاء عملية المسح الضوئي بواسطة المستخدم.";
                }
                else if (errorCode == 0x80210015)
                {
                    error = "الماسح الضوئي غير متصل أو مطفأ. يرجى التحقق من توصيل السكانر بالكهرباء وكابل الـ USB.";
                }
                else
                {
                    error = $"خطأ في الاتصال بالسكانر (0x{errorCode:X}): {comEx.Message}";
                }
            }
            else
            {
                error = $"حدث خطأ أثناء الاتصال بالماسح الضوئي: {inner.Message}";
            }
            return null;
        }
        catch (COMException comEx)
        {
            uint errorCode = (uint)comEx.ErrorCode;
            if (errorCode == 0x80210064)
            {
                error = "تم إلغاء عملية المسح الضوئي بواسطة المستخدم.";
            }
            else if (errorCode == 0x80210015)
            {
                error = "الماسح الضوئي غير متصل أو مطفأ. يرجى التحقق من توصيل السكانر بالكهرباء وكابل الـ USB.";
            }
            else
            {
                error = $"خطأ في الاتصال بالسكانر (0x{errorCode:X}): {comEx.Message}";
            }
            return null;
        }
        catch (Exception ex)
        {
            error = $"حدث خطأ أثناء الاتصال بالماسح الضوئي: {ex.Message}";
            return null;
        }
    }
}

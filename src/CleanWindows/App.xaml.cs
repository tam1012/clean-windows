using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Data;
using CleanWindows.Core;

namespace CleanWindows;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var a = e.Args;
        // Chế độ dòng lệnh để kiểm tra (không mở cửa sổ, không xoá gì trừ thư mục thử trong %TEMP%)
        if (a.Length >= 2 && a[0] is "--report" or "--selftest" or "--tree" or "--dups" or "--health")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                var text = a[0] switch
                {
                    "--report" => await Diagnostics.ReportAsync(),
                    "--selftest" => Diagnostics.SelfTest(),
                    "--tree" => await Diagnostics.TreeAsync(a.Length > 2 ? a[2] : "C:\\"),
                    "--health" => await Diagnostics.HealthAsync(),
                    _ => await Diagnostics.DupsAsync(a.Length > 2 ? a[2] : Env.Downloads),
                };
                File.WriteAllText(a[1], text, Encoding.UTF8);
            }
            catch (Exception ex) { File.WriteAllText(a[1], "LỖI: " + ex, Encoding.UTF8); }
            Shutdown();
            return;
        }
        new MainWindow().Show();
    }
}

/// <summary>Nhóm "KHÔNG NÊN XOÁ" thu gọn mặc định, các nhóm khác mở sẵn.</summary>
public sealed class NotAvoidHeaderConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) =>
        !(value?.ToString() ?? "").StartsWith("KHÔNG", StringComparison.Ordinal);
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

using System.Text;
using Sinh.Core;

namespace Sinh.App;

public partial class MainWindow
{
    internal static string FormatTransfer(string name, TransferReport report)
    {
        var text = new StringBuilder().Append(name).Append(" · ").AppendLine(report.CompletedAt.ToLocalTime().ToString("g"));
        var showDirection = report.Files.Any(file => file.ToSource);
        void AppendFiles(bool updated, string caption)
        {
            var started = false;
            foreach (var file in report.Files)
            {
                if (file.Updated != updated) continue;
                if (!started)
                {
                    text.AppendLine().AppendLine(Localizer.T(caption));
                    started = true;
                }
                text.Append("• ").Append(file.RelativePath);
                if (showDirection) text.Append(file.ToSource ? " · B → A" : " · A → B");
                text.AppendLine();
            }
        }
        AppendFiles(false, "Добавлены");
        AppendFiles(true, "Обновлены");
        return text.ToString().TrimEnd();
    }
}

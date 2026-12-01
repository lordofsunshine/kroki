using System.Windows;
using Kroki.Core;

namespace Kroki;

public partial class MainWindow
{
    public async void PlayDemo()
    {
        ResetFeed();
        Input.Clear();
        Input.Focus();
        string prompt = L.T("почини тесты и покажи, что изменилось", "fix the tests and show what changed");
        foreach (char ch in prompt)
        {
            Input.Text += ch;
            await Task.Delay(30);
        }
        await Task.Delay(700);
        Input.Clear();
        AddRequestCard(prompt);
        await AnimateSendAsync();
        var samples = new List<ActionEvent>
        {
            new() { Kind = ActionKind.FsList, Label = L.T("открыт проект", "project opened"), Info = L.T("12 файлов", "12 files"), Status = ActionStatus.Done, Lang = L.Lang },
            new() { Kind = ActionKind.FsPatch, Label = L.T("внесены изменения", "changes applied"), Info = L.T("3 файла", "3 files"), Added = 12, Removed = 4, Status = ActionStatus.Done, Lang = L.Lang },
            new() { Kind = ActionKind.TestRun, Label = L.T("запуск тестов", "tests started"), Info = L.T("24 сек", "24 s"), Status = ActionStatus.Done, Lang = L.Lang },
            new() { Kind = ActionKind.WebSearch, Label = L.T("поиск информации", "search"), Info = L.T("найдено 5 источников", "5 sources"), Status = ActionStatus.Done, Lang = L.Lang }
        };
        foreach (var sample in samples)
        {
            OnAgentEvent(sample);
            await Task.Delay(1400);
        }

        var plan = new VisualPlan
        {
            Icons = new List<string> { "bug", "code" },
            Title = L.T("Проект собран", "Project built"),
            Lang = L.Lang,
            Scenes = new List<VisualScene>
            {
                new()
                {
                    Kind = "flow",
                    Caption = L.T("ход работы", "workflow"),
                    Nodes = new List<VisualNode>
                    {
                        new() { Id = "a", Label = L.T("проект", "project"), Value = "12", Glyph = "folder" },
                        new() { Id = "b", Label = L.T("правки", "edits"), Value = "3", Glyph = "code", Accent = true },
                        new() { Id = "c", Label = L.T("тесты", "tests"), Value = "24 s", Glyph = "check" }
                    },
                    Links = new List<VisualLink>
                    {
                        new() { From = "a", To = "b" },
                        new() { From = "b", To = "c" }
                    }
                },
                new()
                {
                    Kind = "beforeafter",
                    Caption = L.T("было и стало", "before and after"),
                    Nodes = new List<VisualNode>
                    {
                        new() { Id = "old", Label = L.T("было", "before"), Value = "-4", Glyph = "bug", Role = "object" },
                        new() { Id = "new", Label = L.T("стало", "after"), Value = "+12", Glyph = "circle-check", Role = "result", Accent = true }
                    }
                },
                new()
                {
                    Kind = "anatomy",
                    Caption = L.T("устройство", "how it works"),
                    Nodes = new List<VisualNode>
                    {
                        new() { Id = "pc", Label = L.T("компьютер", "computer"), Glyph = "monitor", Accent = true },
                        new() { Id = "cpu", Label = L.T("процессор", "processor"), Glyph = "cpu" },
                        new() { Id = "ram", Label = L.T("память", "memory"), Glyph = "memory-stick" },
                        new() { Id = "disk", Label = L.T("диск", "disk"), Glyph = "hard-drive" },
                        new() { Id = "keys", Label = L.T("клавиатура", "keyboard"), Glyph = "keyboard" },
                        new() { Id = "net", Label = L.T("сеть", "network"), Glyph = "wifi" }
                    },
                    Links = new List<VisualLink>
                    {
                        new() { From = "pc", To = "cpu" },
                        new() { From = "pc", To = "ram" },
                        new() { From = "pc", To = "disk" },
                        new() { From = "pc", To = "keys", Dashed = true },
                        new() { From = "pc", To = "net", Dashed = true }
                    }
                }
            }
        };
        ShowAnswer(plan);
        ApplyRequestIcons(plan);
        AddStatusPanel(ActionKind.Finish, L.T("готово", "done"), L.T("результат в стопке", "result in the stack"), ActionStatus.Done);
        EmptyState.Visibility = Visibility.Collapsed;
        _ = Dispatcher.BeginInvoke(new Action(ScrollFeed),
            System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }
}

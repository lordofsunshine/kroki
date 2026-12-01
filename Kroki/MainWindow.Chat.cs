using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Kroki.Agent;
using Kroki.Ai;
using Kroki.Storage;

namespace Kroki;

public partial class MainWindow
{
    private ChatSession? _chat;

    private ChatSession EnsureChat(string prompt)
    {
        if (_chat != null)
            return _chat;
        _chat = new ChatSession
        {
            Title = ChatTitle(prompt),
            Workshop = _workshop ?? "",
            Lang = L.Lang
        };
        return _chat;
    }

    private static string ChatTitle(string prompt)
    {
        string text = prompt.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return text.Length <= 80 ? text : text[..80];
    }

    private void StartNewChat(bool focusInput = true)
    {
        if (_busy)
            return;
        _chat = null;
        _conversation.Clear();
        ClearFeed();
        Input.Clear();
        if (focusInput)
            Input.Focus();
    }

    private void OpenChat(ChatSession chat)
    {
        if (_busy)
            return;
        RenderChat(chat);
        HideAllOverlays(false);
        Input.Focus();
    }

    private void RenderChat(ChatSession chat)
    {
        ClearFeed();
        _chat = chat;
        RestoreMemory(chat);
        foreach (var turn in chat.Turns)
        {
            var block = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
            block.Children.Add(BuildRequestCard(turn.Prompt, turn.Plan));
            if (turn.Plan != null)
                BuildAnswer(turn.Plan, block, false);
            ChatHost.Children.Add(block);
        }
        _answer = chat.Turns.LastOrDefault(turn => turn.Plan != null)?.Plan;
        BuildTracker();
        EmptyState.Visibility = chat.Turns.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ScrollFeed();
    }

    private void ArchiveTurn()
    {
        if (RequestHost.Children.Count == 0 && AnswerHost.Children.Count == 0)
            return;
        var block = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        foreach (UIElement child in RequestHost.Children.Cast<UIElement>().ToList())
        {
            RequestHost.Children.Remove(child);
            block.Children.Add(child);
        }
        foreach (UIElement child in AnswerHost.Children.Cast<UIElement>().ToList())
        {
            AnswerHost.Children.Remove(child);
            block.Children.Add(child);
        }
        ChatHost.Children.Add(block);
    }

    private void RestoreMemory(ChatSession chat)
    {
        _conversation.Clear();
        foreach (var turn in chat.Turns.TakeLast(6))
        {
            _conversation.Add(ChatMessage.User(AgentProtocol.WrapUser(turn.Prompt)));
            if (turn.Plan != null)
            {
                string json = JsonSerializer.Serialize(turn.Plan, AgentProtocol.JsonOptions);
                _conversation.Add(ChatMessage.Assistant(json.Length <= 20000 ? json : "Visual answer: " + turn.Plan.Title));
            }
        }
    }

    private async Task<bool> SaveTurnAsync(ChatTurn turn)
    {
        if (_chat == null)
            return false;
        _chat.Turns.Add(turn);
        if (string.IsNullOrWhiteSpace(_chat.Title))
            _chat.Title = ChatTitle(turn.Prompt);
        if (!string.IsNullOrWhiteSpace(_workshop))
            _chat.Workshop = _workshop;
        _chat.Lang = L.Lang;
        var chat = _chat;
        return await Task.Run(() => ChatStore.Save(chat));
    }
}

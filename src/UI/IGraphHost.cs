using System.Windows;

namespace GitGraph.UI
{
    /// <summary>What the graph needs from the application that contains it.</summary>
    public interface IGraphHost
    {
        /// <summary>Shows a dialog on top of the application and returns whether it was accepted.</summary>
        bool ShowDialog(Window dialog);
        void OpenDiff(string leftFile, string rightFile, string leftLabel, string rightLabel, string caption, bool rightIsTemporary);
        void OpenFile(string path);
        string? PickFolder();
    }
}

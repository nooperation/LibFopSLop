using System.Runtime.CompilerServices;
using Avalonia.Controls;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Asks before an editor closes with changes that are not saved. The viewer itself closes without asking.</summary>
    public static class UnsavedChanges
    {
        // The windows that may close as they are
        private static readonly ConditionalWeakTable<Window, object> s_released = [];

        /// <param name="describe">What would be lost, or null when everything is saved.</param>
        /// <param name="save">Saves and tells whether that worked. Without it the question has no Save.</param>
        /// <param name="canSave">Whether saving would keep what would be lost, when that is not always so.</param>
        public static void Guard(Window window, Func<string?> describe, Func<Task<bool>>? save = null, Func<bool>? canSave = null)
        {
            var isAsking = false;
            window.Closing += async (_, e) =>
            {
                if (e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OwnerWindowClosing
                    || s_released.TryGetValue(window, out _)
                    || describe() is not { } lost)
                {
                    return;
                }

                e.Cancel = true;
                if (isAsking)
                {
                    return;
                }

                isAsking = true;
                try
                {
                    if (await MayCloseAsync(window, lost, canSave?.Invoke() == false ? null : save))
                    {
                        CloseWithoutAsking(window);
                    }
                }
                finally
                {
                    isAsking = false;
                }
            };
        }

        public static void CloseWithoutAsking(Window window)
        {
            s_released.AddOrUpdate(window, window);
            window.Close();
        }

        private static async Task<bool> MayCloseAsync(Window window, string lost, Func<Task<bool>>? save)
        {
            if (save is null)
            {
                return await new ConfirmWindow("Discard changes?", $"{lost} not saved.", "Discard", "Keep editing").ShowDialog<bool?>(window) == true;
            }

            return await ConfirmWindow.Choice("Save changes?", $"{lost} not saved.", "Save", "Don't Save").ShowDialog<int?>(window) switch
            {
                0 => await save(),
                1 => true,
                _ => false,
            };
        }
    }
}

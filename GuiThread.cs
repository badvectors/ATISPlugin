using System;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;
using vatsys;
using vatSysToolbox;
using vatSysToolbox.Infrastructure;
using vatSysToolbox.Windows;

namespace ATISPlugin
{
    // Runs work on the GUI thread, which owns every window and control. An exception the work doesn't catch itself
    // would take vatSys down there, so vatSysToolbox's invoker catches it and shows it in the vatSys error window.
    internal static class GuiThread
    {
        // Null if the toolbox couldn't be set up, when the work is run in a plain try/catch instead.
        private static readonly Lazy<IGuiInvoker> Invoker = new Lazy<IGuiInvoker>(() =>
        {
            try { return CreateInvoker(); } catch { return null; }
        });

        // Kept apart so that a toolbox that can't load fails here, inside the try, and not wherever this is used.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static IGuiInvoker CreateInvoker() =>
            new GuiInvoker(new ErrorReporter(Plugin.DisplayName, NullLogger<ErrorReporter>.Instance, new SystemClock()));

        // Queued for the GUI thread with MMI.InvokeOnGUI, as before. vatSys always queues, even when called from the
        // GUI thread itself, so the work runs in the same order and at the same moment as it always has. The toolbox's
        // invoker would run it at once on the GUI thread, which would change that. Once on the GUI thread, the
        // toolbox runs the work and catches what it misses.
        public static void Run(Action work)
        {
            if (work == null) return;

            MMI.InvokeOnGUI(delegate ()
            {
                var invoker = Invoker.Value;

                if (invoker != null)
                {
                    invoker.InvokeOnGUI(_ => work());

                    return;
                }

                try
                {
                    work();
                }
                catch (Exception ex)
                {
                    try { Errors.Add(new Exception(ex.Message), Plugin.DisplayName); } catch { }
                }
            });
        }
    }
}

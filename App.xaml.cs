using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using X1a0reN.Launcher.Injection;

namespace X1a0reN.Launcher
{
    public partial class App : Application
    {
        public App()
        {
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        }

        private static void OnDispatcherUnhandledException(
            object sender,
            DispatcherUnhandledExceptionEventArgs args)
        {
            InjectionLog.WriteException("unhandled UI exception", args.Exception);
        }

        private static void OnUnhandledException(
            object sender,
            UnhandledExceptionEventArgs args)
        {
            InjectionLog.WriteException(
                "unhandled process exception terminating=" + args.IsTerminating,
                args.ExceptionObject as Exception);
        }

        private static void OnUnobservedTaskException(
            object sender,
            UnobservedTaskExceptionEventArgs args)
        {
            InjectionLog.WriteException("unobserved task exception", args.Exception);
        }
    }
}

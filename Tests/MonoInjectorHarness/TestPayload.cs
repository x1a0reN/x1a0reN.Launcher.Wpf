using System;
using System.IO;

namespace Doorstop
{
    public static class Entrypoint
    {
        public static void StartInjected()
        {
            string marker = Environment.GetEnvironmentVariable(
                "X1A0REN_INJECTOR_HARNESS_MARKER");
            if (string.IsNullOrEmpty(marker))
            {
                throw new InvalidOperationException("Harness marker is not configured.");
            }

            File.WriteAllText(marker, "StartInjected");
        }
    }
}

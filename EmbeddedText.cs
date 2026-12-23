using System;
using System.IO;
using System.Reflection;

namespace SO2RAccess
{
    /// <summary>Reads the text files (JSON) compiled into the mod DLL.</summary>
    internal static class EmbeddedText
    {
        /// <summary>
        /// The text of the embedded file whose resource name ends with <paramref name="suffix"/>,
        /// or null when there is none or it cannot be read (logged as "<paramref name="what"/> embedded read error").
        /// </summary>
        public static string Read(string suffix, string what)
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                foreach (var name in asm.GetManifestResourceNames())
                {
                    if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
                    using var stream = asm.GetManifestResourceStream(name);
                    if (stream == null) return null;
                    using var reader = new StreamReader(stream);
                    return reader.ReadToEnd();
                }
            }
            catch (Exception ex)
            {
                MelonLoader.MelonLogger.Msg($"[SO2RAccess] {what} embedded read error: {ex.Message}");
            }
            return null;
        }
    }
}

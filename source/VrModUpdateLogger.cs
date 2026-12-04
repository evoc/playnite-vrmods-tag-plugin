using System;
using Playnite.SDK;

namespace Playnite.VRMods
{
    /// <summary>
    /// Writes everything one class logs to Playnite's <c>extensions.log</c> a second time into
    /// <see cref="VrModUpdateLog"/>, the plugin's own update history.
    ///
    /// Why a wrapper instead of a second call at every site: the update dialog's whole job is the
    /// update, so every line it writes belongs in the update history, and wrapping its logger keeps
    /// the twelve existing <c>Log.Info(...)</c> sites untouched - a place where someone later adds a
    /// log line cannot forget the second write, which is the failure mode of doing it by hand.
    /// The plugin class is the opposite case (its logger carries scan chatter too), so the few
    /// update-relevant lines there are recorded explicitly instead.
    ///
    /// What is copied: INFO, WARN and ERROR. Debug and trace stay in Playnite's log only - this file
    /// is what a user opens to see what happened to his update, and a full library scan's worth of
    /// per-game matcher chatter is what buries that story in the shared log (see
    /// <see cref="VrModUpdateLog"/>).
    ///
    /// Nothing here throws: a log write that fails must not fail the update it is describing.
    /// </summary>
    internal sealed class VrModUpdateLogger : ILogger
    {
        private readonly ILogger _inner;
        private readonly string? _path;

        /// <param name="inner">Playnite's logger, which receives everything as before.</param>
        /// <param name="path">Where <see cref="VrModUpdateLog"/> lives, or null to copy nothing (the
        /// update log is then simply absent, which is how the dialog behaves if it is ever constructed
        /// without one).</param>
        public VrModUpdateLogger(ILogger inner, string? path)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _path = path;
        }

        /// <summary>Passes through, and records the entry in the update log.</summary>
        public void Info(string message)
        {
            _inner.Info(message);
            Copy(UpdateLevel(message), VrModUpdateLog.UpdateLogLevel.Info);
        }

        /// <summary>Passes through with the exception attached, and records the pair on one line.</summary>
        public void Info(Exception exception, string message)
        {
            _inner.Info(exception, message);
            Copy(Join(message, exception), VrModUpdateLog.UpdateLogLevel.Info);
        }

        /// <summary>Passes through only: matcher-level chatter stays out of the user's update history.</summary>
        public void Debug(string message)
        {
            _inner.Debug(message);
        }

        /// <summary>Passes through only, as <see cref="Debug(string)"/>.</summary>
        public void Debug(Exception exception, string message)
        {
            _inner.Debug(exception, message);
        }

        /// <summary>Passes through, and records the entry in the update log.</summary>
        public void Warn(string message)
        {
            _inner.Warn(message);
            Copy(UpdateLevel(message), VrModUpdateLog.UpdateLogLevel.Warn);
        }

        /// <summary>Passes through with the exception attached, and records the pair on one line.</summary>
        public void Warn(Exception exception, string message)
        {
            _inner.Warn(exception, message);
            Copy(Join(message, exception), VrModUpdateLog.UpdateLogLevel.Warn);
        }

        /// <summary>Passes through, and records the entry in the update log.</summary>
        public void Error(string message)
        {
            _inner.Error(message);
            Copy(UpdateLevel(message), VrModUpdateLog.UpdateLogLevel.Error);
        }

        /// <summary>Passes through with the exception attached, and records the pair on one line.</summary>
        public void Error(Exception exception, string message)
        {
            _inner.Error(exception, message);
            Copy(Join(message, exception), VrModUpdateLog.UpdateLogLevel.Error);
        }

        /// <summary>Passes through only, as <see cref="Debug(string)"/>.</summary>
        public void Trace(string message)
        {
            _inner.Trace(message);
        }

        /// <summary>Passes through only, as <see cref="Debug(string)"/>.</summary>
        public void Trace(Exception exception, string message)
        {
            _inner.Trace(exception, message);
        }

        /// <summary>
        /// Appends to the update log when one was asked for. The timestamp is taken here, at the
        /// moment the line was logged - not later, when something reads the file.
        /// </summary>
        /// <summary>What every line this plugin writes into Playnite's shared log starts with.</summary>
        private const string PluginPrefix = "VRMod: ";

        private void Copy(string message, VrModUpdateLog.UpdateLogLevel level)
        {
            if (string.IsNullOrEmpty(_path))
                return;

            VrModUpdateLog.Append(_path, DateTime.Now, level, ForUpdateLog(message));
        }

        /// <summary>
        /// The line as it belongs in the update log: without the plugin's name. Playnite's log is shared
        /// by every extension, so our lines there say whose they are. The update log is ours alone, where
        /// the same three words on every line carry no information at all - and they were only on some of
        /// them (what the update window logged arrived prefixed, what the plugin logged itself did not),
        /// so one file read two ways. Playnite still receives the prefixed line.
        /// </summary>
        private static string ForUpdateLog(string message)
        {
            return message.StartsWith(PluginPrefix, StringComparison.Ordinal)
                ? message.Substring(PluginPrefix.Length)
                : message;
        }

        /// <summary>An exception's own text, on the same entry as the message that explains it.</summary>
        private static string Join(string message, Exception exception)
        {
            if (exception == null)
                return message ?? string.Empty;

            return (message ?? string.Empty) + ": " + exception;
        }

        /// <summary>
        /// The message as logged. Split out so the exception-free overloads read as pass-throughs;
        /// it also gives one place for a message that is null (Playnite's logger accepts that).
        /// </summary>
        private static string UpdateLevel(string message)
        {
            return message ?? string.Empty;
        }
    }
}

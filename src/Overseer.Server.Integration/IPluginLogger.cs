namespace Overseer.Server.Integration;

/// <summary>
/// Logging for a plugin, routed to the host log with the plugin's identity attached.
/// </summary>
public interface IPluginLogger
{
  void Debug(string message);
  void Info(string message);
  void Warn(string message);
  void Error(string message, Exception? exception = null);
}

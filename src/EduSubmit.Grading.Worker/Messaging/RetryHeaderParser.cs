using System.Globalization;
using System.Text;
using EduSubmit.Messaging.Contracts;

namespace EduSubmit.Grading.Worker.Messaging;

public static class RetryHeaderParser
{
    public static int GetRetryCount(IDictionary<string, object?>? headers)
    {
        if (headers is null
            || !headers.TryGetValue(RabbitMqTopologyDefaults.RetryCountHeader, out var rawValue)
            || rawValue is null)
        {
            return 0;
        }

        var parsed = rawValue switch
        {
            int i => i,
            long l => (int)Math.Clamp(l, 0, int.MaxValue),
            short s => s,
            byte b => b,
            sbyte sb => sb,
            uint ui => (int)Math.Min(ui, int.MaxValue),
            ulong ul => (int)Math.Min(ul, int.MaxValue),
            byte[] bytes when int.TryParse(
                Encoding.UTF8.GetString(bytes),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var fromBytes) => fromBytes,
            string str when int.TryParse(
                str,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var fromString) => fromString,
            _ => 0
        };

        return Math.Max(0, parsed);
    }
}

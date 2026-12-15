// Copyright © 2017-2026 QL-Win Contributors
//
// This file is part of QuickLook program.
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <http://www.gnu.org/licenses/>.

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.IO;

namespace QuickLook.Interop;

internal sealed class InteropRequest
{
    private InteropRequest()
    {
    }

    public JObject Message { get; private set; }

    /// <summary>
    /// Integer or string chosen by the client; <c>null</c> for notifications and unparsable messages.
    /// </summary>
    public JToken Id { get; private set; }

    public string Op { get; private set; }

    /// <summary>
    /// Set when the message is not a valid request; it is answered with this error instead of being executed.
    /// </summary>
    public InteropException Error { get; private set; }

    /// <summary>
    /// Notifications get no response, but a message too broken to tell is answered with <c>"id": null</c>.
    /// </summary>
    public bool ExpectsResponse { get; private set; }

    public bool IsShowRequest => Op is "preview.open" or "preview.switch" or "preview.toggle";

    public static InteropRequest Parse(string text)
    {
        JToken token;
        try
        {
            using var reader = new JsonTextReader(new StringReader(text))
            {
                // Keep path-like strings verbatim instead of converting them to DateTime
                DateParseHandling = DateParseHandling.None,
            };

            token = JToken.ReadFrom(reader);

            // Throws if anything but whitespace follows the object
            while (reader.Read())
            {
            }
        }
        catch (JsonException)
        {
            return Invalid(null, true, "Message is not valid JSON");
        }

        if (token is not JObject message)
            return Invalid(null, true, "Message is not a JSON object");

        var id = message["id"];
        if (id?.Type == JTokenType.Null)
            id = null;
        else if (id != null && id.Type is not (JTokenType.Integer or JTokenType.String))
            return Invalid(null, true, "'id' must be an integer or a string");

        if (message["op"] is not JValue { Type: JTokenType.String } op)
            return Invalid(id, id != null, "'op' is missing or not a string");

        return new InteropRequest
        {
            Message = message,
            Id = id,
            Op = (string)op,
            ExpectsResponse = id != null,
        };
    }

    private static InteropRequest Invalid(JToken id, bool expectsResponse, string message)
    {
        return new InteropRequest
        {
            Id = id,
            Error = new InteropException(InteropException.InvalidRequest, message),
            ExpectsResponse = expectsResponse,
        };
    }
}

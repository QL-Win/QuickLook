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

using System;

namespace QuickLook.Interop;

/// <summary>
/// A request failure reported to the client as <c>{"ok": false, "error": {"code": ..., "message": ...}}</c>.
/// </summary>
internal sealed class InteropException(string code, string message) : Exception(message)
{
    public const string InvalidRequest = "invalid_request";
    public const string UnknownOp = "unknown_op";
    public const string InvalidArg = "invalid_arg";
    public const string NotFound = "not_found";
    public const string Filtered = "filtered";
    public const string Internal = "internal";

    public string Code { get; } = code;
}

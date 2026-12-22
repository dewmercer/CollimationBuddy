// windows/CollimationBuddy.Core/CameraErrors.cs
// Purpose:
//   The camera failure that is worth trying again by itself (the Windows counterpart of Swift's isCameraMissing).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

namespace CollimationBuddy.Core;

/// <summary>
/// No camera is plugged in, or it was unplugged. The session keeps trying after this one, so plugging the camera in
/// starts it; any other camera error waits for the user.
/// </summary>
/// <param name="message">What the user is told; a full sentence.</param>
public sealed class CameraMissingException(string message) : Exception(message);

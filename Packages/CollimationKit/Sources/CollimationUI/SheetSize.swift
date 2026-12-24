// Packages/CollimationKit/Sources/CollimationUI/SheetSize.swift
//
// Purpose:
//   The smallest size of a sheet on the Mac.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import SwiftUI

extension View {
    /// Gives a sheet's content a minimum size on the Mac, where a sheet is as big as its content.
    ///
    /// Does nothing on iPhone and iPad: there the system sets the sheet's size, and a sheet at half
    /// height or on a sideways iPhone can be lower than the minimum. The content would then stick
    /// out of the sheet, with its title and Done button out of sight.
    /// - Parameters:
    ///   - minWidth: The smallest width in points, above 0.
    ///   - minHeight: The smallest height in points, above 0.
    /// - Returns: The view.
    @ViewBuilder
    func macSheetSize(minWidth: CGFloat, minHeight: CGFloat) -> some View {
        #if os(macOS)
        frame(minWidth: minWidth, minHeight: minHeight)
        #else
        self
        #endif
    }
}

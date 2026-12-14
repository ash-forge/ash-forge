// Copyright (C) 2026 Daniel Elliott / Barrer Software. All rights reserved.
// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-AshForge-Commercial

using System.Windows;
using System.Windows.Threading;

namespace AshForge.App;

public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Exception root = e.Exception;
        while (root.InnerException != null) root = root.InnerException;
        MessageBox.Show(
            $"Ash Forge encountered an unexpected error:\n\n{root.GetType().Name}: {root.Message}",
            "Ash Forge Error",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }
}

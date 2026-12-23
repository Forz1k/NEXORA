# Shared shell foundation for integration

First integration scaffold; still only the original Foundation pages at runtime. Route and QA names must be declared once, with exact QA flag and an execution scope. A declaration is not permission to run it: composed modules must retain their environment, activation, isolation, and file guards. The existing navigation now chooses from one table. Later additions must register stable IDs; never paste whole alternate versions of MainWindow.xaml or the startup dispatcher.

This scaffold is not the independent feature drafts merged together and does not ship a 1.0 installer. It runs the original Foundation installer/WPF smoke to establish a safe attachment point for later work.

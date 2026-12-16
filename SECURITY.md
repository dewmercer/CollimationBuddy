# Security policy

## Reporting a vulnerability

Please report security problems privately through GitHub: on the repository's **Security** tab, choose **Report a vulnerability**. Don't open a public issue.

Useful things to include: what an attacker could do, the app and version (iPhone, iPad or Mac), and the steps to reproduce it.

You should get a reply within a week. Fixes go into the next TestFlight and App Store build.

## Scope

- The iOS and macOS apps in this repository, including the remote-control link (Bonjour over the local network and Bluetooth LE) between a scope camera and a remote.
- The vendored ZWO camera SDK and libusb in `Vendor/` come from their own projects. Report a problem in them upstream as well.

## Supported versions

Only the latest release is supported.

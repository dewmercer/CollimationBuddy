# libusb

ZWO's camera SDK (`Vendor/ZWO`) needs libusb.

- Version: 1.0.30
- Source: https://github.com/libusb/libusb/releases/download/v1.0.30/libusb-1.0.30.tar.bz2
  (sha256 `fea36f34f9156400209595e300840767ab1a385ede1dc7ee893015aea9c6dbaf`), from https://libusb.info
- Licence: GNU Lesser General Public License 2.1 (see `COPYING`).
- The source is unmodified, and the library is dynamically linked. `libusb-1.0.0.dylib` is
  universal (arm64 + x86_64), built for macOS 15.0, with install name `@rpath/libusb-1.0.0.dylib`.
  It is embedded as a separate, replaceable dylib in the Mac app's Contents/Frameworks.
- The configure override is `ac_cv_func_pipe2=no`, because `pipe2` only exists from macOS 27.
  libusb falls back to `pipe` + `FD_CLOEXEC`.

To rebuild: `Tools/vendor-zwo-sdk.sh <ASI_linux_mac_SDK_V*.tar.bz2> <libusb-1.0.*.tar.bz2>`.

Name:           sithi
Version:        1.0
Release:        1%{?dist}
Summary:        SITHI folder synchronization for the Linux desktop
License:        LicenseRef-SITHI
URL:            https://github.com/grigorywork/SINH
Source0:        SITHI-1.0-linux-x64.tar.gz
Source1:        sithi.desktop
ExclusiveArch:  x86_64
BuildRequires:  desktop-file-utils
Requires:       /usr/bin/gio
Requires:       /usr/bin/dbus-send
Requires:       libicu openssl-libs zlib-ng-compat systemd-libs
Requires:       libX11 libXcursor libXrandr libXi libXrender libXext libXfixes libXinerama libICE libSM
Requires:       libglvnd-glx libglvnd-egl fontconfig freetype
Recommends:     xorg-x11-server-Xwayland
Recommends:     xdg-desktop-portal

# Keep the bundled upstream runtime objects intact and private to this application.
%global debug_package %{nil}
%global __brp_strip %{nil}
%global __brp_strip_comment_note %{nil}
%global __brp_strip_static_archive %{nil}
%global __provides_exclude_from ^%{_libdir}/sithi/.*$
# The debugger reads the adjacent private DAC. The optional LTTng provider is not shipped.
%global __requires_exclude ^libmscordaccore[.]so.*$
%global _binary_payload w6.zstdio
%global _build_id_links none

%description
SITHI synchronizes local folders, mounted network shares and USB storage.
It includes a private .NET runtime and uses X11 or XWayland.

%prep
%setup -q -n SITHI

%build

%install
install -d %{buildroot}%{_libdir}/sithi %{buildroot}%{_bindir}
cp -a ./. %{buildroot}%{_libdir}/sithi/
rm %{buildroot}%{_libdir}/sithi/libcoreclrtraceptprovider.so
chmod 0755 %{buildroot}%{_libdir}/sithi/SITHI
ln -s ../%{_lib}/sithi/SITHI %{buildroot}%{_bindir}/sithi
install -Dm0644 %{SOURCE1} %{buildroot}%{_datadir}/applications/sithi.desktop
install -Dm0644 sithi.png %{buildroot}%{_datadir}/icons/hicolor/256x256/apps/sithi.png

%check
desktop-file-validate %{buildroot}%{_datadir}/applications/sithi.desktop
test -x %{buildroot}%{_bindir}/sithi

%files
%{_libdir}/sithi/
%{_bindir}/sithi
%{_datadir}/applications/sithi.desktop
%{_datadir}/icons/hicolor/256x256/apps/sithi.png

%changelog
* Mon Dec 28 2026 MSS9LN - 1.0-1
- SITHI 1.0 for Fedora 46.

* Mon Dec 28 2026 MSS9LN - 0.7.0~preview.5-1
- Package SITHI for Fedora 46 with the private .NET runtime.

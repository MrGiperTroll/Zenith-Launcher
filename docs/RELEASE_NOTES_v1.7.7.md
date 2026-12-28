<p align="center">
  <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.7.7/ZenithLauncher_Setup_v1.7.7.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download for Windows"/></a>
</p>

Verify your download with [SHA256SUMS.txt](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.7.7/SHA256SUMS.txt) and [SECURITY.md](https://github.com/MrGiperTroll/Zenith-Launcher/blob/main/SECURITY.md). Download the [ZenithLauncher_Portable_v1.7.7.zip](https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.7.7/ZenithLauncher_Portable_v1.7.7.zip) for a portable copy.

### Launch fix

- Fixed a startup crash on Minecraft 1.13–1.16.5 (`UnsatisfiedLinkError: Failed to locate library: glfw.dll`). Native cleanup now checks the LWJGL library family instead of assuming every Java 8 version uses LWJGL 2.
- Affected profiles automatically re-extract the missing DLLs (`glfw.dll`, `jemalloc.dll`, `lwjgl_opengl.dll`, `lwjgl_stb.dll`, `lwjgl_tinyfd.dll`) on the next launch.

[Full changelog](https://github.com/MrGiperTroll/Zenith-Launcher/compare/v1.7.6...v1.7.7)

# BlueBox.Standard
Upstream: [rsh-cyber/BlueBox v1.2.5](https://github.com/rsh-cyber/BlueBox/tree/941d12324647a09634ec32a778517d0c06224a7d/src/BlueBox.Core), MIT, see ../../app/bluebox/LICENSE.txt.
TlgImage.cs omits the upstream desktop preview routine. BurikoBits.cs contains only the bit reader. Program.cs is the DCTool host.
From the repository root, run: dotnet publish native/BlueBox.Imaging -c Release -o app/bluebox
The Windows packaging step runs this command automatically. It also requires the pinned unmodified FFmpeg 9.0.2 Windows x64 executable at app/tools/theora/ffmpeg.exe; use the matching ZIP's tools/theora file. The release script checks its SHA-256. No local backend configuration, game files or pairing records are required.

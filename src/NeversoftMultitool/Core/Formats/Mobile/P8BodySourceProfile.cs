namespace NeversoftMultitool.Core.Formats.Mobile;

// Exact canvas hashes verified by p8_body_source_audit.py; unknown revisions reject.
internal static class P8BodySourceProfile
{
    internal static (int Base, string CacheMode) Find(string classSha256)
    {
        return classSha256 switch
        {
            "07fa02f6f773afb04f66a3a2eefa085e0edf1d57bbe6565112a43a99c01d21d7" => (65, "cached-rotations"),
            "0cf5dbf4b253a1e218e66a72256206b360de0d76e4bc14c6462fb6c9696b99f5" => (77, "runtime-rotations"),
            "11fa477f9794de10276a3999893b600723922eaef52f5e81711b116f1675eade" => (71, "runtime-rotations"),
            "1d31a8b06fce426d5bc0feeb86fe92ebbe0b50c896d22ac81be3b841c5b916fd" => (63, "runtime-rotations"),
            "294b3f83cba0b265ff9abbf229683ad3031e7f563544b1e5db5eb1b2500b2c4f" => (75, "cached-sheet"),
            "2e96067c7d9aaf40683b949644559909b286db4f9d042cc1c02b0f9def76094b" => (76, "cached-rotations"),
            "32f11651dd88d509f0d9f3fce1d07b2db22f54f60bdf570d4d332cffedc31781" => (76, "runtime-rotations"),
            "38aad2c6cdb80babaa103b2a9ca0ceb184e97284300551164a2cf58110bfb078" => (76, "runtime-rotations"),
            "3bb6fdc440317554580984d1819cd84b4dfc74cc4b3f6e667894598e17787435" => (76, "runtime-rotations"),
            "3db601de0e64d9724f457639ead4415e4d2743785d0ca8dfc68b9f8f22efc81a" => (68, "runtime-rotations"),
            "3f64b05d2c7643388eb766e1fc8af4c81bf8828dec5ca2e8e880af92c4e0b68a" => (76, "runtime-rotations"),
            "41724d3a7dffcc29194266d40d07006b0a1b2887b037d92295bbb926f081e6ef" => (68, "runtime-rotations"),
            "443602424cdd0fd586c99f82e871cbe5c99591f07a42181841657a08845e61fa" => (75, "runtime-rotations"),
            "4ba565cf20f6af69c7e965d5c2789929b28bf9f779cb31cb6395b3421d1a90bb" => (76, "cached-rotations"),
            "5573098eed131c2b348aa3edfc69969335b77164f1c35fb755a5200429d22ddd" => (74, "cached-rotations"),
            "5c8607cf8bfdc86d0ff65f2abe9844fa9f27c74c6a21650ed3f57494c5821d54" => (57, "runtime-rotations"),
            "5ff6d79fc72f9d9f3bead274d5f500087a7e9cff1d32baa8c9e599a4b0c6570b" => (47, "runtime-rotations"),
            "692a7ce5d96545909c441fa53f3b601882cc3ca961578fb2bc84c4c3109b8c3c" => (67, "cached-sheet"),
            "79aca88897fdb36f4e3e34a0e9e948aab0d65a2c55ebb9881a931ababf6b5552" => (47, "runtime-rotations"),
            "7bfc6a3bf5e9b9edb152818c6d5b91067bb50648fba8def267478b9da3918e1c" => (74, "runtime-rotations"),
            "806859144c9edf48af4a77e8ab21e15bbcb83de82e237fb251e20830091cc92f" => (76, "runtime-rotations"),
            "857b73650d271cdc3e1f56930b5107ce6445357cbdc1241b81f6ff82b7f12bc7" => (76, "runtime-rotations"),
            "8b55eaab62194cdee2147356ffd5705b9832b391b6000cee44aa12671d1483f6" => (55, "cached-sheet"),
            "8fcbbcc0c33578e22d8317b171ed2e733cffb4ecedb31016ef51087f4c6d3bb4" => (76, "runtime-rotations"),
            "93a8e9e5a65bfbf80595f7e317372d06a7769923c284f6215ad93ff1fb05796f" => (74, "cached-rotations"),
            "95b10058f0b28043fef8ba97302728bdc657bfc0eef4c6d5114a60d2a8468585" => (70, "runtime-rotations"),
            "9e772955d89b454ba2d7c7cc1b1a8b322c6a4592226db1ef8a0fc5e8b9070819" => (76, "cached-rotations"),
            "a53625113a1df2a7652274a2fa18bfe65bac84dd995ca9e139460f830346173d" => (75, "cached-rotations"),
            "a7698b2f0525018f6bad41adac7b6c036f2c44e8e50ef7580128a86736e495f8" => (65, "cached-rotations"),
            "a7d0bb0208aba6c86ad50516a2711f091a69cd586a6a22c8285b9a377c143b5d" => (76, "cached-rotations"),
            "ab9912f9a053d5f393191469a6569939cb5827dca421be196d3f6d72dee9ece0" => (76, "runtime-rotations"),
            "b6b1a5afe99793d31fde34e7d45bd735807ade7575ad8ad81d6ee2290dda4063" => (73, "runtime-rotations"),
            "b8eb257c4826df7909e8b2e903bceeb12e82cf8d95e7f67a180d618f18cac5fe" => (76, "cached-rotations"),
            "c1cb53961d1dd9f9e5ff4f1a579e72de6b92b8b53b9a7df4106e94ff206f5793" => (76, "runtime-rotations"),
            "c55bec56528cd0223b175808074806426471bb632ecc1b6b002950e467d123fe" => (72, "runtime-rotations"),
            "c8766ad082cd57db273d2a29d9603bfebb76d0f06f957daa351f35e769fe5be2" => (76, "runtime-rotations"),
            "c9a1ddf17cc9da25eefe648e90b0208e9bf652c381d735daca094a351abc9cd1" => (76, "runtime-rotations"),
            "cc4e5eff47101f0564420d886e7541251eea0824480074b8df955328492244b9" => (76, "runtime-rotations"),
            "d66728740bddab6be029781f162d2df9af3325c168d0a25b57da39134656880f" => (76, "runtime-rotations"),
            "d931e6920a270d7f55e2e2728540e083986a815fa4d038967dec7ad0e996f044" => (76, "runtime-rotations"),
            "e510183786ebd8e2ee6d12dad8573de2d42ab925d26c3ca96650f22bcd06c192" => (72, "runtime-rotations"),
            "e6e2d5de92e4c743bf8869d15e7344ad9841cdd57e3011f5d134131f25500332" => (76, "runtime-rotations"),
            "ec0f9faae312f0160b87589d0b6754c758010d963620bf8fcc7d58f90a0bdcff" => (76, "cached-rotations"),
            "f55f9ac7045a5b3193918312f9e5c5455be826406d76d11ef2114084f1c8b522" => (51, "runtime-rotations"),
            "f62c1174cb699f4bc5394af3cd6728f559a26c52ae0da96101dfa38e210e32cd" => (76, "cached-rotations"),
            "f8753a2c173bb5ba4d92ff315325cd628c858ebfad9a8f47cd73424b57ed2289" => (76, "runtime-rotations"),
            _ => throw new InvalidDataException("This canvas has no verified P8 body-cell source profile.")
        };
    }
}

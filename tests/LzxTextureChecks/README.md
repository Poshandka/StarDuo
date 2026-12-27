# SD-107 · LZX 纹理上传对照

使用本机 Steam 的 `Content` 目录、构建缓存中项目固定的 MonoGame 源码 ZIP 和 .NET 10。输出目录需在源码与游戏目录外，每次使用新目录。

```sh
python3 -B tests/LzxTextureChecks/check.py \
  --monogame-zip "$cache/downloads/$(python3 -c 'import json; print(json.load(open("packaging/dependencies.json"))["monogame"][1])')" \
  --content "$content" --artifacts "$out"
```

脚本核对 ZIP 摘要，按构建顺序应用项目的 MonoGame 补丁，在同一个小型检查程序中编译上游与修订版的纹理读取器。两者共用真实的 LZX 解码器。读取 Abigail 与简中光标图时，核对非零像素起点、逐字节结果、读取终点和临时缓冲池使用。用实际光照缓存代码复读上传内容。另用合成记录对照普通流、长短不符的尾部、共享资源、重载、格式转换、DXT3、打包宽度、多级纹理和尺寸不符的回退。

纹理上传以内存接收代替 GPU。脚本静态核对 iOS 全图上传中的参数校验、非零偏移传递、固定指针与同步调用。测试未覆盖设备驱动、真机峰值或特定 Mod 组合的启动结果。

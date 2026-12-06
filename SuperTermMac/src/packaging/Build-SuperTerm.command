#!/bin/bash
set -euo pipefail

fail() {
    printf '%s\n' "$*" >&2
    exit 1
}

[[ "$(uname -s)" == Darwin ]] || fail '请在 macOS 上运行此脚本。'
[[ "$#" -le 1 ]] || fail '用法：Build-SuperTerm.command [源码 ZIP 或目录的路径]'
script_dir="$(cd "$(dirname "$0")" && pwd -P)"
source_input="${1:-$script_dir/SuperTermMac-source.zip}"
if [[ "$#" -eq 0 && ! -f "$source_input" ]]; then
    source_input="$script_dir/SuperTermMac-source"
fi
if [[ "$source_input" != /* ]]; then
    source_input="$PWD/$source_input"
fi
if [[ -d "$source_input" ]]; then
    [[ -f "$source_input/build-macos.ps1" && -f "$source_input/SuperTermMac.csproj" ]] ||
        fail "源码目录缺少构建文件。请检查目录 ${source_input}"
elif [[ ! -f "$source_input" ]]; then
    fail "找不到源码。请将 SuperTermMac-source.zip 或已解压的 SuperTermMac-source 目录放到 ${script_dir}"
fi

mac_version="$(/usr/bin/sw_vers -productVersion)"
mac_major="${mac_version%%.*}"
[[ "$mac_major" -ge 12 ]] || fail "SuperTerm 需要 macOS 12 或更高版本。当前为 ${mac_version}"
arch=x64
go_arch=amd64
rust_host=x86_64-apple-darwin
pwsh_hash=09a7af0ec9ecac489725e9c22343c6ca33ee35d02a448f6ee20f596fdd2e2446
go_hash=394baae971332f2bc783d6e2004ae57101479bd3b06ed8209a3fe3570d4ce498
dotnet8_hash=273bfca1f5b5019d4dbec47dce3543ebe825510934e2fb86f5433ca32e0690a824261d1e561a9d3140b8f806048dc1a280c979058de0a966c1acc672abf7c0bb
dotnet10_hash=88ca5dac50562b619f852b1b9845f85243f00434be52d2149db18ab4dc05f527f3fca8e1dac82e87b9eeb46a98de1ba4a6d612714caf2222f37b95aeebb611b6
if [[ "$(/usr/sbin/sysctl -n hw.optional.arm64 2>/dev/null || true)" == 1 ]]; then
    arch=arm64
    go_arch=arm64
    rust_host=aarch64-apple-darwin
    pwsh_hash=afd9b5dc4aa1934f4a2bab906efc443f7e576e4ba501f3d355b121e3f6ec3c1a
    go_hash=e3a42e67a7a8acf450ebada2b074c7ca863000ca514907b7185b45e8f5cdff57
    dotnet8_hash=c2930ce6363417165142e5610992df1430b1cf93f4b5ac31027da611a6bc089a73e7062eed0200be3e4a32db893a92c86fc27816a53521e5b041aafba0aa1215
    dotnet10_hash=1c9a13f625d0c08f08ef5a53597bababe3d2473527e98db2199210940c69dd5fc599a39a4d7c30ebf297ca2334a81b2f64b9bf05ff99585de9af4a5d85215e96
fi
dotnet_version=10.0.404
dotnet_hash="$dotnet10_hash"
if [[ "$mac_major" -lt 15 ]]; then
    dotnet_version=8.0.428
    dotnet_hash="$dotnet8_hash"
fi

applications_dir="$HOME/Applications"
cache_dir="$HOME/Library/Caches/SuperTermLocalBuild"
mkdir -p "$applications_dir" "$cache_dir/downloads"
work_dir="$(mktemp -d "$applications_dir/.SuperTerm-build.XXXXXXXX")"
phase='提取源码'
backup="$work_dir/previous/SuperTerm.app"
destination=''
install_lock="$applications_dir/.SuperTerm-install"
has_install_lock=0
finish() {
    result="$?"
    trap - EXIT
    trap '' INT TERM HUP
    if [[ "$result" != 0 && -d "$backup" ]]; then
        if [[ -e "$destination" || -L "$destination" ]] || ! mv -h "$backup" "$destination"; then
            printf '\n旧版应用保存在 %s\n' "$backup" >&2
            if [[ "$has_install_lock" == 1 ]]; then rmdir "$install_lock" || true; fi
            exit 1
        fi
    fi
    rm -rf "$work_dir" || true
    if [[ "$has_install_lock" == 1 ]]; then rmdir "$install_lock" || true; fi
    if [[ "$result" != 0 ]]; then
        printf '\nSuperTerm 在「%s」阶段停止，请查看上方的错误信息。\n' "$phase" >&2
    fi
    exit "$result"
}
trap finish EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
trap 'exit 129' HUP

source_dir="$work_dir/source"
if [[ -d "$source_input" ]]; then
    /usr/bin/ditto "$source_input" "$source_dir"
else
    /usr/bin/ditto -x -k "$source_input" "$source_dir"
fi
[[ -f "$source_dir/build-macos.ps1" && -f "$source_dir/SuperTermMac.csproj" ]] ||
    fail '源码缺少 SuperTerm 构建文件。请使用配套的源码包。'
rdp_dir="$source_dir/prebuilt-rdp"
[[ -f "$rdp_dir/$rust_host/release/superterm-rdp" ]] ||
    fail '源码包缺少预编译的远程桌面组件。请将新版 SuperTermMac-source.zip 放在脚本旁边。'

matches_hash() {
    local result
    result="$(/usr/bin/shasum -a "$2" -- "$1")" || return 1
    [[ "${result%% *}" == "$3" ]]
}

download_verified() {
    local url="$1" filename="$2" algorithm="$3" expected="$4"
    local cached="$cache_dir/downloads/$filename" staged="$work_dir/$filename.download"
    if [[ -f "$cached" ]] && matches_hash "$cached" "$algorithm" "$expected"; then
        return
    fi
    printf '\n正在下载 %s\n' "$filename"
    /usr/bin/curl -q --fail --show-error --location --proto '=https' --proto-redir '=https' \
        --connect-timeout 20 --retry 3 --output "$staged" "$url"
    matches_hash "$staged" "$algorithm" "$expected" || fail "下载文件的校验失败：$filename"
    mv -f "$staged" "$cached"
}

unpack_tool() {
    local url="$1" filename="$2" algorithm="$3" digest="$4" destination="$5"
    download_verified "$url" "$filename" "$algorithm" "$digest"
    mkdir -p "$destination"
    /usr/bin/tar -xf "$cache_dir/downloads/$filename" -C "$destination"
}

phase='准备构建工具'
printf '正在准备 macOS %s 上的 %s 构建环境。首次运行需要联网下载工具和依赖。\n' "$mac_version" "$arch"
dotnet_name="dotnet-sdk-$dotnet_version-osx-$arch.tar.gz"
unpack_tool "https://builds.dotnet.microsoft.com/dotnet/Sdk/$dotnet_version/$dotnet_name" \
    "$dotnet_name" 512 "$dotnet_hash" "$work_dir/dotnet"
pwsh_name="powershell-7.4.22-osx-$arch.tar.gz"
unpack_tool "https://github.com/PowerShell/PowerShell/releases/download/v7.4.22/$pwsh_name" \
    "$pwsh_name" 256 "$pwsh_hash" "$work_dir/powershell"
go_name="go1.26.11.darwin-$go_arch.tar.gz"
unpack_tool "https://dl.google.com/go/$go_name" "$go_name" 256 "$go_hash" "$work_dir"
export DOTNET_ROOT="$work_dir/dotnet"
export DOTNET_CLI_HOME="$cache_dir/dotnet"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export NUGET_PACKAGES="$cache_dir/nuget"
export GOTOOLCHAIN=local
export GOMODCACHE="$cache_dir/go-modules"
export GOCACHE="$cache_dir/go-build-$arch"

phase='编译和签名'
printf '\n%s\n' '正在编译 SuperTerm 和终端助手，远程桌面组件使用随包提供的预编译版本。'
set -- -Architecture "$arch" -Dotnet "$DOTNET_ROOT/dotnet" -Go "$work_dir/go/bin/go" -RdpTargetDirectory "$rdp_dir" -AppOnly
if [[ "$mac_major" -lt 15 ]]; then
    set -- "$@" -Monterey
fi
chmod +x "$work_dir/powershell/pwsh"
"$work_dir/powershell/pwsh" -NoLogo -NoProfile -File "$source_dir/build-macos.ps1" "$@"

phase='安装已签名的应用'
shopt -s nullglob
set -- "$source_dir"/dist/osx-"$arch"-*/SuperTerm.app
[[ "$#" == 1 ]] || fail '构建完成后找不到唯一的 SuperTerm.app。'
built_app="$1"
/usr/bin/codesign --verify --deep --strict "$built_app"

is_superterm_app() {
    [[ -d "$1" && ! -L "$1" ]] &&
        [[ "$(/usr/libexec/PlistBuddy -c 'Print :CFBundleIdentifier' "$1/Contents/Info.plist" 2>/dev/null)" == app.superterm.desktop ]]
}

if /usr/bin/pgrep -x -u "$UID" SuperTerm >/dev/null; then
    printf '\n请在 SuperTerm 中按 ⌘Q 退出。退出后会继续安装。\n'
    while /usr/bin/pgrep -x -u "$UID" SuperTerm >/dev/null; do sleep 1; done
fi

mkdir "$install_lock" 2>/dev/null || fail "另一个构建正在安装 SuperTerm，请稍后重试。安装锁位于 $install_lock"
has_install_lock=1
if /usr/bin/pgrep -x -u "$UID" SuperTerm >/dev/null; then
    fail 'SuperTerm 已重新打开。退出后请重新运行构建脚本。'
fi

destination="$applications_dir/SuperTerm.app"
if [[ ! -e "$destination" && ! -L "$destination" ]]; then
    # Reuse the earlier builder's installation path when it identifies one app.
    legacy_app=''
    for candidate in "$applications_dir"/SuperTerm\ Local.*/SuperTerm.app; do
        if ! is_superterm_app "$candidate"; then continue; fi
        if [[ -n "$legacy_app" ]]; then legacy_app=''; break; fi
        legacy_app="$candidate"
    done
    if [[ -n "$legacy_app" ]]; then destination="$legacy_app"; fi
fi

if [[ -e "$destination" || -L "$destination" ]]; then
    is_superterm_app "$destination" || fail "安装位置已被其他文件占用：$destination"
    mkdir "$work_dir/previous"
    mv -h "$destination" "$backup"
fi
mv -h "$built_app" "$destination"
printf '\n本机构建和临时签名完成。\n%s\n' "$destination"
/usr/bin/open -R "$destination" || true

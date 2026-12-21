#!/usr/bin/env bash
# arena.sh [SceneKey] [Tag] : start the test copy with the mod and get into an endless arena run.
set -e
SCENE=${1:-FleshArenaEndless}; TAG=${2:-arena}
T=/c/coop-anything/local/gorn2-coop/tools
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w $T/launch.ps1)" -Tag "$TAG"
$T/bwait "s['active']=='Hub'" 240
$T/b "get T:Il2CppCortopia.Scripts.Core.SceneLoadManager.Instance.LoadSceneWithTransition(\"$SCENE\", T:UnityEngine.Color.black, 0.2f, 0)" >/dev/null
$T/bwait "s['active']=='$SCENE'" 180
# Endless waits for the VR player's salute: bump the SaluteEvent counter instead (SALUTE=0 skips: no waves).
[ "${SALUTE:-1}" = "0" ] && exit 0
$T/b 'get all:Il2CppCortopia.Scripts.ReactiveComponents.IntegerCounterGlobalVariable.Where("SaluteEvent")[0].IncreaseCounter()'

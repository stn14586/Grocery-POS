#!/usr/bin/env bash
# Runs the real release APK on an emulator and opens the barcode scanner the way a person does:
# billing screen -> Scan barcode -> allow the camera -> camera screen -> Back -> billing screen.
# Fails if the app crashes. Usage: scanner-smoke.sh app.apk output-folder
set -u
APK="$1"; OUT="$2"; PKG=com.vsv.bill; mkdir -p "$OUT"
fail() { echo "::error::$1"; adb exec-out screencap -p > "$OUT/failed.png"; adb logcat -d -b crash | tee "$OUT/crash.txt" | head -60; adb logcat -d > "$OUT/logcat.txt"; exit 1; }
no_crash() { if adb logcat -d -b crash | grep -q "$PKG"; then fail "VSV Bill crashed: $1"; fi; [ -n "$(adb shell pidof $PKG)" ] || fail "VSV Bill is not running: $1"; }
top() { adb shell dumpsys activity activities | grep -m1 -E "topResumedActivity|mResumedActivity|ResumedActivity"; }
# Tap the first thing on screen whose text (or button id) matches.
tap() {
  for i in $(seq 1 15); do
    adb shell uiautomator dump /sdcard/ui.xml >/dev/null 2>&1; adb shell cat /sdcard/ui.xml > "$OUT/ui.xml" 2>/dev/null
    B=$(tr '>' '\n' < "$OUT/ui.xml" | grep -m1 -E "$1" | grep -oE 'bounds="\[[0-9]+,[0-9]+\]\[[0-9]+,[0-9]+\]"' | grep -oE '[0-9]+' | tr '\n' ' ')
    if [ -n "$B" ]; then set -- "$1" $B; echo "tap: $1"; adb shell input tap $((($2 + $4) / 2)) $((($3 + $5) / 2)); return 0; fi
    sleep 2
  done
  return 1
}

adb root >/dev/null; sleep 3; adb wait-for-device
adb install -r "$APK" || fail "could not install"
# An app that is already connected to a shop PC: made-up shop data.
UIDN=$(adb shell stat -c %u /data/data/$PKG | tr -d '\r')
cat > /tmp/catalog.json <<'J'
{"shop":"Test Shop","upi_id":"","phone_billing":true,"items":[{"id":1,"name":"Test Salt","brand":"","plu":null,"sbw":false,"opts":[{"b":1,"no":null,"mrp":28,"price":26,"exp":null,"stock":5}]}],"barcodes":[["8901058851427",1,1]]}
J
cat > /tmp/vsv.xml <<'X'
<?xml version='1.0' encoding='utf-8' standalone='yes' ?>
<map><string name="server">10.0.2.2:8765</string><string name="pin">0000</string></map>
X
adb shell mkdir -p /data/data/$PKG/files /data/data/$PKG/shared_prefs
adb push /tmp/catalog.json /data/data/$PKG/files/catalog.json; adb push /tmp/vsv.xml /data/data/$PKG/shared_prefs/vsv.xml
adb shell chown -R $UIDN:$UIDN /data/data/$PKG/files /data/data/$PKG/shared_prefs; adb shell restorecon -R /data/data/$PKG
adb logcat -c; adb logcat -b crash -c

adb shell am start -W -n $PKG/.MainActivity; sleep 6
no_crash "on start"; adb exec-out screencap -p > "$OUT/1-billing.png"
tap 'Scan barcode' || fail "Scan barcode button not found"
sleep 4; no_crash "when the scanner opened"; adb exec-out screencap -p > "$OUT/2-permission.png"
tap 'permission_allow_foreground_only_button|permission_allow_button' || fail "Android did not ask for the camera"
sleep 6; no_crash "after the camera was allowed"; adb exec-out screencap -p > "$OUT/3-scanner.png"
top | grep -q CaptureActivity || fail "The scanner screen is not open: $(top)"
adb shell dumpsys media.camera | grep -qE "Client package: *$PKG|$PKG" || fail "The camera is not in use by VSV Bill"
adb shell input keyevent BACK; sleep 3; no_crash "after Back"
top | grep -q MainActivity || fail "Back did not return to billing: $(top)"
tap 'Scan barcode' || fail "Scan barcode button not found the second time"
sleep 5; no_crash "opening the scanner again"; top | grep -q CaptureActivity || fail "The scanner did not open again"
echo "Scanner opens, uses the camera and goes back: OK (Android $(adb shell getprop ro.build.version.release), API $(adb shell getprop ro.build.version.sdk))"

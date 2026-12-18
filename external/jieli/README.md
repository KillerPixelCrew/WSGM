# JieLi upgrade engine

`JL_upgradeUtility_x64.dll` is JieLi Technology's closed firmware upgrade engine, taken unchanged
from Acer's Predator Sense for Handheld 1.0.1563.0 (`Handheld.Desktop\Assets\RefDlls`). WSGM ships
it beside its executable so LibHandheld can flash the Atlas controllers without Predator Sense
installed. `jieli.lock.json` pins the source and hash. It is proprietary and not covered by WSGM's
licence; see docs/decisions.md, "Firmware updates run inside WSGM".

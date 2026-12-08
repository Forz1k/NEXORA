# 0.6 RGB: first safe slice

The RGB page offers a manual read-only OpenRGB SDK check. It connects only to the loopback address `127.0.0.1:6742`, once per click, with a two-second total deadline. It requests the SDK version, controller count, and at most eight controller descriptions. Only a bounded category and sanitized name/vendor pairs are displayed; raw data, identifiers and serial numbers are not retained, and the feature does not start OpenRGB, touch devices, write LEDs or persist responses. A reported count is not evidence that a specific device can be controlled.

Packet behavior follows the [OpenRGB SDK protocol](https://gitlab.com/CalcProgrammer1/OpenRGB/-/blob/master/Documentation/OpenRGBSDK.md): The client negotiates no greater than protocol 5, reads the four-byte count, and requests metadata by index using the negotiated protocol. If version negotiation does not answer, a fresh connection requests count only without claiming compatibility. A list change aborts detailed inventory for that click. Tests use a disposable loopback SDK fixture and synthetic binary replies; CI does not start OpenRGB or access physical RGB hardware.

A later hardware test must verify availability with the intended OpenRGB version and devices using its local SDK. Any LED write needs identified devices, explicit action, rate limits and reversible failure handling. Keep platform/vendor adapters disabled unless independently verified.

## Offline palette preview

Five fixed palettes and three simulated zones show how brightness and group selection would look. They do not map to detected controllers; selecting a profile, group or brightness cannot contact OpenRGB, save hardware state or write physical colors. The installed protected-mode smoke exercises two presets, group filtering and brightness while the SDK check is disabled.

The inventory displays common stable device categories from the [upstream RGBController device-type table](https://github.com/CalcProgrammer1/OpenRGB/blob/master/Documentation/RGBControllerAPI.md). Unknown and newer categories stay unknown. Categorization uses the already returned metadata and adds no new requests, hardware grouping, LED write, or persistent information. Fixtures cover a known type and a future unknown value.

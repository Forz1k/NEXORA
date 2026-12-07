# 0.6 RGB: first safe slice

The RGB page offers a manual read-only OpenRGB SDK check. It connects only to the loopback address `127.0.0.1:6742`, once per click, with a two-second total deadline. It only requests the SDK controller count; it does not read controller identifiers, start OpenRGB, touch devices, write LEDs or persist responses. A reported count is not evidence that a specific device can be controlled.

Packet behavior follows the [OpenRGB SDK protocol](https://gitlab.com/CalcProgrammer1/OpenRGB/-/blob/master/Documentation/OpenRGBSDK.md): controller count is request ID 0 with an empty body and a four-byte count reply. Versioned details and writes are deliberately not implemented. Tests use synthetic binary replies; CI does not start OpenRGB or access physical RGB hardware.

A later hardware test must verify availability with the intended OpenRGB version and devices using its local SDK. Any LED write needs identified devices, explicit action, rate limits and reversible failure handling. Keep platform/vendor adapters disabled unless independently verified.

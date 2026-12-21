# V17: desktop widget cadence
Clock, calendar, uptime and the system-disk card no longer require a
one-second timer when they are the only visible widgets. The desktop host
keeps periodic parent/child identity and work-area checks (at most five
seconds), and schedules earlier ticks at displayed wall-clock and uptime
minute boundaries. A display notification requests revalidation after 50 ms.
Visible CPU, RAM, network and combined boards retain the one-second cadence.
While Explorer hides the board, no labels are sampled and host validity is
checked every five seconds. Lock, sleep, Gaming Boost, user preferences and
the accepted WPF rendering engine are unchanged.

Foundation tests cover timing bounds, distinct clocks, visibility, invalid
samples and the work-area deadline. Installed Windows smoke checks an actual
owned disk-only child window and the quiet → invalidated → quiet transition.
A different schedule is not evidence of lower measured CPU use or of working
on a particular monitor. Those require the separately consented physical QA.

#include "test.h"
#include "timer_core/restore.h"

static void check_decision(tc_reset_class_t reason, bool rtc, bool nvs, tc_restore_source_t source, bool running)
{
    tc_restore_t d = tc_restore_decide(reason, rtc, nvs);
    CHECK_EQ_INT((int)source, (int)d.source);
    CHECK_EQ_INT(running ? 1 : 0, d.resume_running ? 1 : 0);
}

/* The chip stayed powered: the talk runs on from RTC memory */
static void a_crash_software_or_usb_reset_resumes_from_rtc(void)
{
    const tc_reset_class_t resumes[] = { TC_RESET_CRASH, TC_RESET_SOFTWARE, TC_RESET_USB };
    for (unsigned i = 0; i < sizeof resumes / sizeof resumes[0]; i++) {
        check_decision(resumes[i], true, false, TC_RESTORE_RTC, true);
        check_decision(resumes[i], true, true, TC_RESTORE_RTC, true);
        /* RTC lost, flash record left: paused, the gap is unknown */
        check_decision(resumes[i], false, true, TC_RESTORE_NVS, false);
        check_decision(resumes[i], false, false, TC_RESTORE_NONE, false);
    }
}

/* The power may have been gone for any time: the newer RTC record, but paused */
static void a_brownout_or_unknown_reset_restores_paused(void)
{
    const tc_reset_class_t paused[] = { TC_RESET_BROWNOUT, TC_RESET_OTHER };
    for (unsigned i = 0; i < sizeof paused / sizeof paused[0]; i++) {
        check_decision(paused[i], true, false, TC_RESTORE_RTC, false);
        check_decision(paused[i], true, true, TC_RESTORE_RTC, false);
        check_decision(paused[i], false, true, TC_RESTORE_NVS, false);
        check_decision(paused[i], false, false, TC_RESTORE_NONE, false);
    }
}

/* After a power-on RTC memory is garbage even if it decodes; only the flash record counts */
static void a_power_on_uses_only_the_flash_record(void)
{
    check_decision(TC_RESET_POWERON, true, false, TC_RESTORE_NONE, false);
    check_decision(TC_RESET_POWERON, true, true, TC_RESTORE_NVS, false);
    check_decision(TC_RESET_POWERON, false, true, TC_RESTORE_NVS, false);
    check_decision(TC_RESET_POWERON, false, false, TC_RESTORE_NONE, false);
}

int main(void)
{
    RUN(a_crash_software_or_usb_reset_resumes_from_rtc);
    RUN(a_brownout_or_unknown_reset_restores_paused);
    RUN(a_power_on_uses_only_the_flash_record);
    return TEST_RESULT();
}

#include <stdint.h>

#include "test.h"
#include "timer_core/line.h"

static int parse(const char *text, tc_line_t *out)
{
    return tc_line_parse(text, strlen(text), out);
}

static void state_line_with_deviation(void)
{
    tc_line_t l;
    CHECK(parse("{\"v\":1,\"c\":\"#00A000\",\"d\":90}", &l));
    CHECK_EQ_INT(TC_LINE_STATE, l.type);
    CHECK_EQ_INT(0x00A000, l.color);
    CHECK(l.has_deviation);
    CHECK_EQ_INT(90, l.deviation_s);
}

static void state_line_with_negative_and_null_deviation(void)
{
    tc_line_t l;
    CHECK(parse("{\"v\":1,\"c\":\"#c00000\",\"d\":-45}", &l));
    CHECK_EQ_INT(0xC00000, l.color);
    CHECK_EQ_INT(-45, l.deviation_s);
    CHECK(parse("{\"v\":1,\"c\":\"#000000\",\"d\":null}", &l));
    CHECK(!l.has_deviation);
}

static void length_and_ended_lines(void)
{
    tc_line_t l;
    CHECK(parse("{\"v\":1,\"L\":2700}", &l));
    CHECK_EQ_INT(TC_LINE_LENGTH, l.type);
    CHECK_EQ_INT(2700, l.length_s);
    CHECK(parse("{\"v\":1,\"state\":\"ended\"}", &l));
    CHECK_EQ_INT(TC_LINE_ENDED, l.type);
}

static void whitespace_field_order_extra_fields_and_cr_are_accepted(void)
{
    tc_line_t l;
    CHECK(parse(" { \"L\" : 60 , \"v\" : 1 , \"x\" : [1] } ", &l) == 0);
    CHECK(parse(" { \"L\" : 60 , \"v\" : 1 , \"x\" : \"y\" } ", &l));
    CHECK_EQ_INT(60, l.length_s);
    CHECK(parse("{\"v\":1,\"L\":61}\r", &l));
    CHECK_EQ_INT(61, l.length_s);
}

static void null_length_means_unknown(void)
{
    tc_line_t l = { .length_s = 4242 };
    CHECK(parse("{\"v\":1,\"L\":null}", &l));
    CHECK_EQ_INT(TC_LINE_LENGTH, l.type);
    CHECK_EQ_INT(0, l.length_s);
}

static void many_unknown_fields_are_ignored(void)
{
    tc_line_t l;
    /* 9 fields, one more than the old limit of 8 */
    CHECK(parse("{\"v\":1,\"a\":1,\"b\":2,\"c2\":3,\"e\":4,\"f\":5,\"g\":6,\"h\":7,\"L\":2700}", &l));
    CHECK_EQ_INT(TC_LINE_LENGTH, l.type);
    CHECK_EQ_INT(2700, l.length_s);

    /* As many fields as a 127-byte line can hold: "v", "L" and one-letter names that cannot repeat them */
    char line[TC_LINE_MAX_BYTES];
    size_t n = (size_t)snprintf(line, sizeof line, "{\"v\":1,\"L\":5");
    int fields = 2;
    while (n + 6 <= TC_LINE_MAX_BYTES - 2) {
        n += (size_t)snprintf(line + n, sizeof line - n, ",\"%c\":0", "0123456789ACDEFGHIJKMNOPQR"[fields - 2]);
        fields++;
    }
    snprintf(line + n, sizeof line - n, "}");
    CHECK(strlen(line) <= TC_LINE_MAX_BYTES - 1);
    CHECK(fields > 20);
    CHECK(parse(line, &l));
    CHECK_EQ_INT(5, l.length_s);
}

static void length_limit_counts_the_terminator(void)
{
    tc_line_t l;
    char line[200];
    const char *head = "{\"v\":1,\"L\":5,\"p\":\"";
    const char *tail = "\"}";
    size_t pad = (TC_LINE_MAX_BYTES - 1) - strlen(head) - strlen(tail);
    snprintf(line, sizeof line, "%s%*s%s", head, (int)pad, "", tail);
    for (size_t i = strlen(head); i < strlen(head) + pad; i++) {
        line[i] = 'x';
    }
    CHECK_EQ_INT(TC_LINE_MAX_BYTES - 1, strlen(line));
    CHECK(parse(line, &l));

    snprintf(line, sizeof line, "%s%*s%s", head, (int)pad + 1, "", tail);
    CHECK(parse(line, &l) == 0);
}

static void invalid_lines_are_dropped_and_leave_out_untouched(void)
{
    static const char *const bad[] = {
        "",
        "not json",
        "{\"v\":1,\"L\":5",
        "[1,2]",
        "{\"L\":5}",
        "{\"v\":2,\"L\":5}",
        "{\"v\":\"1\",\"L\":5}",
        "{\"v\":1.0,\"L\":5}",
        "{\"v\":1e0,\"L\":5}",
        "{\"v\":01,\"L\":5}",
        "{\"v\":1}",
        "{\"v\":1,\"x\":1}",
        "{\"v\":1,\"t\":5,\"run\":true}",
        "{\"v\":1,\"c\":\"#00A000\",\"d\":0,\"L\":5}",
        "{\"v\":1,\"c\":\"green\",\"d\":0}",
        "{\"v\":1,\"c\":\"#00A00\",\"d\":0}",
        "{\"v\":1,\"c\":\"#00A00G\",\"d\":0}",
        "{\"v\":1,\"c\":\"#00A000\"}",
        "{\"v\":1,\"c\":\"#00A000\",\"d\":\"90\"}",
        "{\"v\":1,\"c\":\"#00A000\",\"d\":1.5}",
        "{\"v\":1,\"c\":\"#00A000\",\"d\":3000000000}",
        "{\"v\":1,\"L\":0}",
        "{\"v\":1,\"L\":-5}",
        "{\"v\":1,\"L\":\"2700\"}",
        "{\"v\":1,\"L\":true}",
        "{\"v\":1,\"L\":1.5}",
        "{\"v\":1,\"state\":\"paused\"}",
        "{\"v\":1,\"state\":\"ende\"}",
        "{\"v\":1,\"L\":5,\"L\":6}",
        "{\"v\":1,\"L\":5} x",
        "{\"v\":1,\"L\":5,}",
        "{\"v\":1,\"s\\\"\":1,\"L\":5}",
        "{\"v\":1,\"L\":{\"x\":1}}",
    };
    for (size_t i = 0; i < sizeof bad / sizeof bad[0]; i++) {
        tc_line_t l = { .type = TC_LINE_ENDED, .length_s = 4242 };
        int ok = parse(bad[i], &l);
        if (ok) {
            printf("accepted but should drop: %s\n", bad[i]);
        }
        CHECK(!ok);
        CHECK_EQ_INT(4242, l.length_s);
    }
}

static void any_json_whitespace_is_accepted(void)
{
    tc_line_t l;
    CHECK(parse("{\t\"v\":1,\n\"L\":5\r\n}", &l));
    CHECK_EQ_INT(5, l.length_s);
    CHECK(parse("{ \"v\" :\t1 ,\r\"state\"\n:\"ended\" }", &l));
    CHECK_EQ_INT(TC_LINE_ENDED, l.type);
}

static void unknown_fields_may_hold_any_flat_json_value(void)
{
    tc_line_t l;
    CHECK(parse("{\"v\":1,\"a\":false,\"b\":true,\"n\":null,\"s\":\"\",\"L\":5}", &l));
    CHECK(parse("{\"v\":1,\"a\":0,\"b\":-0,\"c2\":0.5,\"e\":1E+2,\"f\":2e-3,\"g\":-1.25e7,\"L\":5}", &l));
    CHECK(parse("{\"v\":1,\"big\":99999999999999999999,\"L\":5}", &l));
    CHECK_EQ_INT(5, l.length_s);
}

static void deviation_covers_the_int32_range(void)
{
    tc_line_t l;
    CHECK(parse("{\"v\":1,\"c\":\"#000000\",\"d\":-2147483648}", &l));
    CHECK_EQ_INT(INT32_MIN, l.deviation_s);
    CHECK(parse("{\"v\":1,\"c\":\"#000000\",\"d\":2147483647}", &l));
    CHECK_EQ_INT(INT32_MAX, l.deviation_s);
}

static void colour_accepts_both_hex_cases(void)
{
    tc_line_t l;
    CHECK(parse("{\"v\":1,\"c\":\"#abcdef\",\"d\":null}", &l));
    CHECK_EQ_INT(0xABCDEF, l.color);
    CHECK(parse("{\"v\":1,\"c\":\"#ABCDEF\",\"d\":null}", &l));
    CHECK_EQ_INT(0xABCDEF, l.color);
    CHECK(parse("{\"v\":1,\"c\":\"#9a0B1c\",\"d\":null}", &l));
    CHECK_EQ_INT(0x9A0B1C, l.color);
}

static void malformed_values_and_structure_are_dropped(void)
{
    static const char *const bad[] = {
        "{}",
        "{\"v\":1,\"L\":5,\"x\":\"abc",
        "{\"v\":1,\"x\":\"a\tb\",\"L\":5}",
        "{\"v\":1,\"x\":\"a\nb\",\"L\":5}",
        "{\"v\":1,\"x\":1.,\"L\":5}",
        "{\"v\":1,\"x\":1.e3,\"L\":5}",
        "{\"v\":1,\"x\":1e,\"L\":5}",
        "{\"v\":1,\"x\":1E+,\"L\":5}",
        "{\"v\":1,\"x\":-,\"L\":5}",
        "{\"v\":1,\"x\":-01,\"L\":5}",
        "{\"v\":1,\"x\":.5,\"L\":5}",
        "{\"v\":1,\"x\":fals,\"L\":5}",
        "{\"v\":1,\"x\":nul,\"L\":5}",
        "{\"v\":1,\"x\":True,\"L\":5}",
        "{\"v\":1,\"L\":5,\"x\":tru",
        "{\"v\":1,\"L\":",
        "{\"v\":1,\"L\" 5}",
        "{\"v\":1,\"L\":5 \"x\":1}",
        "{\"v\":1,L:5}",
        "{\"v\":1,\"c\":\"#000000\",\"d\":-2147483649}",
        "{\"v\":1,\"c\":\"#000000\",\"d\":2147483648}",
        "{\"v\":1,\"c\":\"#000000\",\"d\":false}",
        "{\"v\":1,\"c\":123456,\"d\":0}",
        "{\"v\":1,\"c\":\"x00A000\",\"d\":0}",
        "{\"v\":1,\"c\":\"#00A00/\",\"d\":0}",
        "{\"v\":1,\"c\":\"#00a0g0\",\"d\":0}",
        "{\"v\":1,\"state\":1}",
        "{\"v\":1,\"state\":\"ender\"}",
        "{\"v\":1,\"state\":null}",
        /* Lines cut off inside a number */
        "{\"v\":1,\"L\":5,\"x\":-",
        "{\"v\":1,\"L\":5,\"x\":0",
        "{\"v\":1,\"L\":5,\"x\":1.",
        "{\"v\":1,\"L\":5,\"x\":1.5",
        "{\"v\":1,\"L\":5,\"x\":1e5",
    };
    for (size_t i = 0; i < sizeof bad / sizeof bad[0]; i++) {
        tc_line_t l = { .type = TC_LINE_ENDED, .length_s = 4242 };
        int ok = parse(bad[i], &l);
        if (ok) {
            printf("accepted but should drop: %s\n", bad[i]);
        }
        CHECK(!ok);
        CHECK_EQ_INT(4242, l.length_s);
    }
}

static void null_arguments_are_rejected(void)
{
    tc_line_t l;
    CHECK(!tc_line_parse(NULL, 0, &l));
    CHECK(!tc_line_parse("{\"v\":1,\"L\":5}", 13, NULL));
}

static void status_line_is_formatted_with_terminator(void)
{
    char buf[64];
    CHECK_EQ_INT(48, tc_line_format_status(buf, sizeof buf, 612, true, false, 80));
    CHECK_EQ_STR("{\"v\":1,\"t\":612,\"run\":true,\"auto\":false,\"br\":80}\n", buf);
    tc_line_format_status(buf, sizeof buf, 0, false, false, 100);
    CHECK_EQ_STR("{\"v\":1,\"t\":0,\"run\":false,\"auto\":false,\"br\":100}\n", buf);
}

/* #72: "auto" is always sent, true only while the timer would obey a start line */
static void status_line_carries_auto(void)
{
    char buf[64];
    CHECK_EQ_INT(46, tc_line_format_status(buf, sizeof buf, 0, false, true, 30));
    CHECK_EQ_STR("{\"v\":1,\"t\":0,\"run\":false,\"auto\":true,\"br\":30}\n", buf);
    /* The longest status line stays well under the protocol's line limit */
    int longest = tc_line_format_status(buf, sizeof buf, UINT32_MAX, false, false, 100);
    CHECK_EQ_INT(57, longest);
    CHECK(longest < TC_LINE_MAX_BYTES);
}

static void status_line_reports_a_too_small_buffer(void)
{
    char buf[49];
    CHECK_EQ_INT(-1, tc_line_format_status(buf, 10, 612, true, false, 80));
    /* 48 characters need 49 bytes with the terminator */
    CHECK_EQ_INT(-1, tc_line_format_status(buf, 48, 612, true, false, 80));
    CHECK_EQ_INT(48, tc_line_format_status(buf, 49, 612, true, false, 80));
    CHECK_EQ_INT(-1, tc_line_format_status(NULL, sizeof buf, 612, true, false, 80));
    CHECK_EQ_INT(-1, tc_line_format_status(buf, 0, 612, true, false, 80));
}

/* #9: the laptop's brightness line, 30 to 100 percent */
static void brightness_line(void)
{
    tc_line_t l = { .type = TC_LINE_ENDED };
    CHECK(parse("{\"v\":1,\"B\":30}", &l));
    CHECK_EQ_INT(TC_LINE_BRIGHTNESS, l.type);
    CHECK_EQ_INT(30, l.brightness);
    CHECK(parse("{\"B\":100,\"v\":1,\"x\":1}\r", &l));
    CHECK_EQ_INT(100, l.brightness);

    static const char *const bad[] = {
        "{\"v\":1,\"B\":29}",      "{\"v\":1,\"B\":101}",     "{\"v\":1,\"B\":0}",
        "{\"v\":1,\"B\":-60}",     "{\"v\":1,\"B\":316}",     "{\"v\":1,\"B\":65596}",
        "{\"v\":1,\"B\":60.5}",    "{\"v\":1,\"B\":\"60\"}",  "{\"v\":1,\"B\":null}",
        "{\"v\":1,\"B\":true}",    "{\"v\":2,\"B\":60}",      "{\"v\":1,\"b\":60}",
        "{\"v\":1,\"br\":60}",     "{\"v\":1,\"B\":60,\"L\":5}",
        "{\"v\":1,\"B\":60,\"cmd\":\"start\"}",
    };
    for (size_t i = 0; i < sizeof bad / sizeof bad[0]; i++) {
        l.type = TC_LINE_ENDED;
        l.brightness = 42;
        if (parse(bad[i], &l)) {
            printf("accepted but should drop: %s\n", bad[i]);
            CHECK(false);
        }
        CHECK_EQ_INT(TC_LINE_ENDED, l.type);
        CHECK_EQ_INT(42, l.brightness);
    }
}

/* #72: the laptop's start line */
static void start_line(void)
{
    tc_line_t l = { .type = TC_LINE_ENDED, .length_s = 4242 };
    CHECK(parse("{\"v\":1,\"cmd\":\"start\"}", &l));
    CHECK_EQ_INT(TC_LINE_START, l.type);
    CHECK_EQ_INT(0, l.length_s);

    l.type = TC_LINE_ENDED;
    CHECK(parse(" { \"cmd\" : \"start\" , \"x\" : 1 , \"v\" : 1 }\r", &l));
    CHECK_EQ_INT(TC_LINE_START, l.type);
}

/* Any other command, a non-string cmd, or cmd next to another type is dropped, never "ended" */
static void unknown_commands_and_cmd_with_another_type_are_dropped(void)
{
    static const char *const bad[] = {
        "{\"v\":1,\"cmd\":\"stop\"}",
        "{\"v\":1,\"cmd\":\"START\"}",
        "{\"v\":1,\"cmd\":\"start \"}",
        "{\"v\":1,\"cmd\":\"starts\"}",
        "{\"v\":1,\"cmd\":\"star\"}",
        "{\"v\":1,\"cmd\":\"\"}",
        "{\"v\":1,\"cmd\":1}",
        "{\"v\":1,\"cmd\":null}",
        "{\"v\":1,\"cmd\":true}",
        "{\"v\":1,\"cmd\":\"start\",\"cmd\":\"start\"}",
        "{\"v\":1,\"cmd\":\"start\",\"state\":\"ended\"}",
        "{\"v\":1,\"cmd\":\"start\",\"L\":5}",
        "{\"v\":1,\"cmd\":\"start\",\"c\":\"#00A000\",\"d\":0}",
        "{\"v\":1,\"cmd\":\"start\",\"t\":0,\"run\":false}",
        "{\"v\":1,\"cmd\":\"start\",\"fw\":\"v0.1.0\"}",
        "{\"v\":2,\"cmd\":\"start\"}",
        "{\"cmd\":\"start\"}",
    };
    for (size_t i = 0; i < sizeof bad / sizeof bad[0]; i++) {
        tc_line_t l = { .type = TC_LINE_LENGTH, .length_s = 4242 };
        int ok = parse(bad[i], &l);
        if (ok) {
            printf("accepted but should drop: %s\n", bad[i]);
        }
        CHECK(!ok);
        CHECK_EQ_INT(TC_LINE_LENGTH, l.type);
        CHECK_EQ_INT(4242, l.length_s);
    }
}

static void version_line_is_formatted_with_terminator(void)
{
    char buf[TC_LINE_MAX_BYTES];
    CHECK_EQ_INT(33, tc_line_format_version(buf, sizeof buf, "v0.1.0-3-gabc1234"));
    CHECK_EQ_STR("{\"v\":1,\"fw\":\"v0.1.0-3-gabc1234\"}\n", buf);
    tc_line_format_version(buf, sizeof buf, "1ac6a99-dirty");
    CHECK_EQ_STR("{\"v\":1,\"fw\":\"1ac6a99-dirty\"}\n", buf);
}

static void version_line_replaces_unsafe_characters_and_cuts_long_versions(void)
{
    char buf[TC_LINE_MAX_BYTES];
    tc_line_format_version(buf, sizeof buf, "a\"b\\c d/e");
    CHECK_EQ_STR("{\"v\":1,\"fw\":\"a_b_c_d_e\"}\n", buf);
    /* Allowed: letters, digits and . - + _; neighbours of the ranges are replaced */
    tc_line_format_version(buf, sizeof buf, "Az09.-+_[`{~@:");
    CHECK_EQ_STR("{\"v\":1,\"fw\":\"Az09.-+_______\"}\n", buf);
    /* ESP-IDF holds at most 31 characters, and so does the line */
    tc_line_format_version(buf, sizeof buf, "0123456789012345678901234567890overflow");
    CHECK_EQ_STR("{\"v\":1,\"fw\":\"0123456789012345678901234567890\"}\n", buf);
    CHECK(strlen(buf) <= TC_LINE_MAX_BYTES);
}

static void version_line_without_a_version_says_unknown(void)
{
    char buf[TC_LINE_MAX_BYTES];
    tc_line_format_version(buf, sizeof buf, "");
    CHECK_EQ_STR("{\"v\":1,\"fw\":\"unknown\"}\n", buf);
    tc_line_format_version(buf, sizeof buf, NULL);
    CHECK_EQ_STR("{\"v\":1,\"fw\":\"unknown\"}\n", buf);
    char small[10];
    CHECK_EQ_INT(-1, tc_line_format_version(small, sizeof small, "v0.1.0"));
    CHECK_EQ_INT(-1, tc_line_format_version(NULL, sizeof buf, "v0.1.0"));
    CHECK_EQ_INT(-1, tc_line_format_version(buf, 0, "v0.1.0"));
}

static void version_line_is_not_a_laptop_line(void)
{
    tc_line_t l;
    CHECK(!parse("{\"v\":1,\"fw\":\"v0.1.0\"}", &l));
}

/* fw is a line type of its own: next to state the line holds two types and is no ended line (#73) */
static void a_line_with_two_types_including_fw_is_dropped(void)
{
    tc_line_t l = { .type = TC_LINE_LENGTH, .length_s = 4242 };
    CHECK(!parse("{\"v\":1,\"state\":\"ended\",\"fw\":\"v0.1.0\"}", &l));
    CHECK(!parse("{\"v\":1,\"L\":5,\"fw\":\"v0.1.0\"}", &l));
    CHECK_EQ_INT(4242, l.length_s);
}

static void strings_must_be_utf8(void)
{
    static const char *const bad[] = {
        "{\"v\":1,\"x\":\"\x80\",\"L\":5}",             /* stray continuation byte */
        "{\"v\":1,\"x\":\"\xC0\xAF\",\"L\":5}",         /* overlong '/' */
        "{\"v\":1,\"x\":\"\xC1\xBF\",\"L\":5}",         /* overlong */
        "{\"v\":1,\"x\":\"\xE0\x80\xAF\",\"L\":5}",     /* overlong, 3 bytes */
        "{\"v\":1,\"x\":\"\xED\xA0\x80\",\"L\":5}",     /* surrogate */
        "{\"v\":1,\"x\":\"\xF0\x80\x80\xAF\",\"L\":5}", /* overlong, 4 bytes */
        "{\"v\":1,\"x\":\"\xF4\x90\x80\x80\",\"L\":5}", /* above U+10FFFF */
        "{\"v\":1,\"x\":\"\xF5\x80\x80\x80\",\"L\":5}",
        "{\"v\":1,\"x\":\"\xFF\",\"L\":5}",
        "{\"v\":1,\"x\":\"\xE2\x82\",\"L\":5}",         /* cut off before the quote */
        "{\"v\":1,\"x\":\"\xC3" "A\",\"L\":5}",         /* continuation byte missing */
        "{\"v\":1,\"\xC3\xA4\xFF\":1,\"L\":5}",         /* in a key */
        "{\"v\":1,\"state\":\"ended\xC3\"}",
    };
    for (size_t i = 0; i < sizeof bad / sizeof bad[0]; i++) {
        tc_line_t l;
        int ok = parse(bad[i], &l);
        if (ok) {
            printf("accepted but should drop: case %u\n", (unsigned)i);
        }
        CHECK(!ok);
    }

    tc_line_t l;
    /* a umlaut, the euro sign, a 4-byte emoji and the highest code point */
    CHECK(parse("{\"v\":1,\"x\":\"\xC3\xA4\xE2\x82\xAC\xF0\x9F\x98\x80\xF4\x8F\xBF\xBF\",\"L\":5}", &l));
    CHECK_EQ_INT(5, l.length_s);
    CHECK(parse("{\"v\":1,\"\xC3\xA4\":\"\xED\x9F\xBF\xEE\x80\x80\",\"L\":6}", &l));
    CHECK_EQ_INT(6, l.length_s);
}

int main(void)
{
    RUN(state_line_with_deviation);
    RUN(state_line_with_negative_and_null_deviation);
    RUN(length_and_ended_lines);
    RUN(whitespace_field_order_extra_fields_and_cr_are_accepted);
    RUN(null_length_means_unknown);
    RUN(many_unknown_fields_are_ignored);
    RUN(length_limit_counts_the_terminator);
    RUN(invalid_lines_are_dropped_and_leave_out_untouched);
    RUN(any_json_whitespace_is_accepted);
    RUN(unknown_fields_may_hold_any_flat_json_value);
    RUN(deviation_covers_the_int32_range);
    RUN(colour_accepts_both_hex_cases);
    RUN(malformed_values_and_structure_are_dropped);
    RUN(null_arguments_are_rejected);
    RUN(status_line_is_formatted_with_terminator);
    RUN(status_line_carries_auto);
    RUN(status_line_reports_a_too_small_buffer);
    RUN(start_line);
    RUN(brightness_line);
    RUN(unknown_commands_and_cmd_with_another_type_are_dropped);
    RUN(version_line_is_formatted_with_terminator);
    RUN(version_line_replaces_unsafe_characters_and_cuts_long_versions);
    RUN(version_line_without_a_version_says_unknown);
    RUN(version_line_is_not_a_laptop_line);
    RUN(a_line_with_two_types_including_fw_is_dropped);
    RUN(strings_must_be_utf8);
    return TEST_RESULT();
}

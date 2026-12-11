#include "test.h"
#include "timer_core/framer.h"

/* Feeds text and returns how many lines came out; the last one is copied to out */
static int feed(tc_framer_t *f, const char *text, size_t n, char *out, size_t *out_len)
{
    int lines = 0;
    for (size_t i = 0; i < n; i++) {
        const char *line;
        size_t len;
        if (tc_framer_push(f, text[i], &line, &len)) {
            memcpy(out, line, len);
            out[len] = '\0';
            *out_len = len;
            lines++;
        }
    }
    return lines;
}

static void fill(char *buf, size_t chars, const char *end)
{
    memset(buf, 'x', chars);
    strcpy(buf + chars, end);
}

static void a_line_of_127_bytes_plus_newline_is_accepted(void)
{
    tc_framer_t f;
    tc_framer_init(&f);
    char in[200], out[200];
    size_t len = 0;
    fill(in, TC_LINE_MAX_BYTES - 1, "\n");
    CHECK_EQ_INT(1, feed(&f, in, strlen(in), out, &len));
    CHECK_EQ_INT(TC_LINE_MAX_BYTES - 1, len);
}

static void a_line_of_128_bytes_plus_newline_is_dropped_and_the_next_accepted(void)
{
    tc_framer_t f;
    tc_framer_init(&f);
    char in[400], out[200];
    size_t len = 0;
    fill(in, TC_LINE_MAX_BYTES, "\n{\"v\":1,\"L\":5}\n");
    CHECK_EQ_INT(1, feed(&f, in, strlen(in), out, &len));
    CHECK_EQ_STR("{\"v\":1,\"L\":5}", out);
}

static void a_line_of_126_bytes_plus_crlf_is_accepted_with_its_cr(void)
{
    tc_framer_t f;
    tc_framer_init(&f);
    char in[200], out[200];
    size_t len = 0;
    fill(in, TC_LINE_MAX_BYTES - 2, "\r\n");
    CHECK_EQ_INT(1, feed(&f, in, strlen(in), out, &len));
    CHECK_EQ_INT(TC_LINE_MAX_BYTES - 1, len);
    CHECK(out[len - 1] == '\r');
}

/* A JSON length line of exactly chars bytes, padded in an unknown field, followed by end */
static void length_line(char *buf, size_t chars, const char *end)
{
    const char *head = "{\"v\":1,\"L\":61,\"p\":\"";
    const char *tail = "\"}";
    size_t pad = chars - strlen(head) - strlen(tail);
    strcpy(buf, head);
    memset(buf + strlen(head), 'x', pad);
    strcpy(buf + strlen(head) + pad, tail);
    strcat(buf, end);
}

/* #138: framer and parser together at the limit, as a Windows laptop sends it (CRLF) */
static void a_126_byte_line_with_crlf_goes_through_framer_and_parser(void)
{
    tc_framer_t f;
    tc_framer_init(&f);
    char in[200], out[200];
    size_t len = 0;
    length_line(in, TC_LINE_MAX_BYTES - 2, "\r\n");
    CHECK_EQ_INT(TC_LINE_MAX_BYTES, strlen(in));
    CHECK_EQ_INT(1, feed(&f, in, strlen(in), out, &len));

    tc_line_t parsed;
    CHECK(tc_line_parse(out, len, &parsed));
    CHECK_EQ_INT(TC_LINE_LENGTH, parsed.type);
    CHECK_EQ_INT(61, parsed.length_s);
}

static void a_127_byte_line_with_crlf_is_dropped_and_the_next_parsed(void)
{
    tc_framer_t f;
    tc_framer_init(&f);
    char in[400], out[200];
    size_t len = 0;
    length_line(in, TC_LINE_MAX_BYTES - 1, "\r\n{\"v\":1,\"L\":5}\r\n");
    CHECK_EQ_INT(TC_LINE_MAX_BYTES + 1 + strlen("{\"v\":1,\"L\":5}\r\n"), strlen(in));
    CHECK_EQ_INT(1, feed(&f, in, strlen(in), out, &len));

    tc_line_t parsed;
    CHECK(tc_line_parse(out, len, &parsed));
    CHECK_EQ_INT(TC_LINE_LENGTH, parsed.type);
    CHECK_EQ_INT(5, parsed.length_s);
}

static void a_line_split_across_reads_comes_out_whole(void)
{
    tc_framer_t f;
    tc_framer_init(&f);
    char out[200];
    size_t len = 0;
    const char *parts[] = { "{\"v\":1,", "\"L\":27", "00}\n{\"v\"", ":1,\"L\":5}\n" };
    CHECK_EQ_INT(0, feed(&f, parts[0], strlen(parts[0]), out, &len));
    CHECK_EQ_INT(0, feed(&f, parts[1], strlen(parts[1]), out, &len));
    CHECK_EQ_INT(1, feed(&f, parts[2], strlen(parts[2]), out, &len));
    CHECK_EQ_STR("{\"v\":1,\"L\":2700}", out);
    CHECK_EQ_INT(1, feed(&f, parts[3], strlen(parts[3]), out, &len));
    CHECK_EQ_STR("{\"v\":1,\"L\":5}", out);
}

static void an_empty_line_comes_out_empty(void)
{
    tc_framer_t f;
    tc_framer_init(&f);
    char out[200];
    size_t len = 99;
    CHECK_EQ_INT(1, feed(&f, "\n", 1, out, &len));
    CHECK_EQ_INT(0, len);
}

static void null_arguments_are_ignored(void)
{
    tc_framer_t f;
    const char *line;
    size_t len;
    tc_framer_init(NULL);
    tc_framer_init(&f);
    CHECK(!tc_framer_push(NULL, '\n', &line, &len));
    CHECK(!tc_framer_push(&f, '\n', NULL, &len));
    CHECK(!tc_framer_push(&f, '\n', &line, NULL));
}

/* The link loop for one read: bytes are recorded and pushed, an empty read may expire the line */
static int read_at(tc_framer_t *f, uint32_t now_ms, const char *text, char *out, size_t *out_len)
{
    size_t n = strlen(text);
    if (n == 0) {
        tc_framer_expire(f, now_ms);
        return 0;
    }
    tc_framer_received(f, now_ms);
    return feed(f, text, n, out, out_len);
}

/* A laptop program that died mid-line leaves a fragment; the next program's L must still apply (#73) */
static void a_fragment_left_for_500_ms_is_dropped_and_the_next_length_line_applies(void)
{
    tc_framer_t f;
    tc_framer_init(&f);
    char out[200];
    size_t len = 0;
    CHECK_EQ_INT(0, read_at(&f, 1000, "{\"v\":1,\"c\":\"#FF", out, &len));
    read_at(&f, 1300, "", out, &len);
    read_at(&f, 1500, "", out, &len);
    CHECK_EQ_INT(1, read_at(&f, 2600, "{\"v\":1,\"L\":2700}\n", out, &len));
    CHECK_EQ_STR("{\"v\":1,\"L\":2700}", out);
    tc_line_t l;
    CHECK(tc_line_parse(out, len, &l));
    CHECK_EQ_INT(TC_LINE_LENGTH, l.type);
    CHECK_EQ_INT(2700, l.length_s);
}

static void a_fragment_younger_than_500_ms_is_kept(void)
{
    tc_framer_t f;
    tc_framer_init(&f);
    char out[200];
    size_t len = 0;
    read_at(&f, 1000, "{\"v\":1,", out, &len);
    read_at(&f, 1499, "", out, &len);
    CHECK_EQ_INT(1, read_at(&f, 1520, "\"L\":5}\n", out, &len));
    CHECK_EQ_STR("{\"v\":1,\"L\":5}", out);
}

/*
 * A display-lock stall longer than 500 ms between two reads: the rest of the line waits in the
 * driver buffer, so the next read returns bytes and nothing expires
 */
static void a_stalled_reader_with_the_rest_buffered_keeps_the_line(void)
{
    tc_framer_t f;
    tc_framer_init(&f);
    char out[200];
    size_t len = 0;
    read_at(&f, 1000, "{\"v\":1,\"L\":", out, &len);
    CHECK_EQ_INT(1, read_at(&f, 2500, "2700}\n", out, &len));
    CHECK_EQ_STR("{\"v\":1,\"L\":2700}", out);
}

static void expire_reports_only_a_discarded_fragment(void)
{
    tc_framer_t f;
    tc_framer_init(&f);
    char out[200];
    size_t len = 0;
    CHECK(!tc_framer_expire(&f, 5000)); /* nothing buffered: nothing to log */
    read_at(&f, 6000, "x", out, &len);
    CHECK(!tc_framer_expire(&f, 6499));
    CHECK(tc_framer_expire(&f, 6500));
    CHECK(!tc_framer_expire(&f, 9000)); /* already discarded */
    CHECK(!tc_framer_expire(NULL, 9000));
    tc_framer_received(NULL, 9000);
}

static void an_overlong_line_expires_too(void)
{
    tc_framer_t f;
    tc_framer_init(&f);
    char in[200], out[200];
    size_t len = 0;
    fill(in, TC_LINE_MAX_BYTES + 10, "");
    read_at(&f, 1000, in, out, &len);
    CHECK(tc_framer_expire(&f, 1500));
    CHECK_EQ_INT(1, read_at(&f, 1600, "{\"v\":1,\"L\":5}\n", out, &len));
    CHECK_EQ_STR("{\"v\":1,\"L\":5}", out);
}

static void expiry_survives_tick_wraparound(void)
{
    tc_framer_t f;
    tc_framer_init(&f);
    char out[200];
    size_t len = 0;
    read_at(&f, UINT32_MAX - 100u, "{", out, &len);
    CHECK(!tc_framer_expire(&f, 300u));
    CHECK(tc_framer_expire(&f, 400u));
}

int main(void)
{
    RUN(a_line_of_127_bytes_plus_newline_is_accepted);
    RUN(a_line_of_128_bytes_plus_newline_is_dropped_and_the_next_accepted);
    RUN(a_line_of_126_bytes_plus_crlf_is_accepted_with_its_cr);
    RUN(a_126_byte_line_with_crlf_goes_through_framer_and_parser);
    RUN(a_127_byte_line_with_crlf_is_dropped_and_the_next_parsed);
    RUN(a_line_split_across_reads_comes_out_whole);
    RUN(an_empty_line_comes_out_empty);
    RUN(null_arguments_are_ignored);
    RUN(a_fragment_left_for_500_ms_is_dropped_and_the_next_length_line_applies);
    RUN(a_fragment_younger_than_500_ms_is_kept);
    RUN(a_stalled_reader_with_the_rest_buffered_keeps_the_line);
    RUN(expire_reports_only_a_discarded_fragment);
    RUN(an_overlong_line_expires_too);
    RUN(expiry_survives_tick_wraparound);
    return TEST_RESULT();
}

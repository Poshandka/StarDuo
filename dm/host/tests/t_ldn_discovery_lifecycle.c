// A Bonjour reply can finish after UIKit has backgrounded and resumed the app.
// Exercise the production worker with controllable DNS-SD IPC cancellation.
#include <dns_sd.h>
#include <poll.h>
static __typeof__(DNSServiceRegister) test_register;
static __typeof__(DNSServiceBrowse) test_browse;
static __typeof__(DNSServiceResolve) test_resolve;
static __typeof__(DNSServiceUpdateRecord) test_update;
static __typeof__(DNSServiceRefSockFD) test_sock;
static __typeof__(DNSServiceRefDeallocate) test_deallocate;
static __typeof__(DNSServiceProcessResult) test_process;
static __typeof__(poll) test_poll;
#define DNSServiceRegister test_register
#define DNSServiceBrowse test_browse
#define DNSServiceResolve test_resolve
#define DNSServiceUpdateRecord test_update
#define DNSServiceRefSockFD test_sock
#define DNSServiceRefDeallocate test_deallocate
#define DNSServiceProcessResult test_process
#define poll test_poll
#include "../hle_ldn.c"
#undef poll
#include <assert.h>

__thread _Atomic int dm_host_work;
void dm_thread_native_wait(int entering) { (void)entering; }
void hle_bind_system_event(void *ev, int autoclear) { (void)ev; (void)autoclear; }
uint64_t hle_system_event_binding(void *ev) { return !!ev; }
int hle_signal_system_event_binding(uint64_t id) { return !!id; }

typedef struct {
    int used, kind, fd[2];
    DNSServiceBrowseReply browse;
    void *context;
} fake_ref;
static fake_ref fake[32];
static pthread_mutex_t gate = PTHREAD_MUTEX_INITIALIZER;
static pthread_cond_t condition = PTHREAD_COND_INITIALIZER;
static unsigned allocated, retired, polls;
static int processing, release_reply;

static DNSServiceErrorType new_ref(DNSServiceRef *out, int kind, void *context) {
    pthread_mutex_lock(&gate);
    assert(allocated < sizeof fake / sizeof fake[0]);
    fake_ref *f = &fake[allocated++]; f->used = 1; f->kind = kind; f->context = context;
    assert(!pipe(f->fd)); *out = (DNSServiceRef)f;
    pthread_cond_broadcast(&condition); pthread_mutex_unlock(&gate); return 0;
}
static DNSServiceErrorType test_register(DNSServiceRef *out, DNSServiceFlags flags, uint32_t interface,
        const char *name, const char *type, const char *domain, const char *host, uint16_t port,
        uint16_t size, const void *txt, DNSServiceRegisterReply callback, void *context) {
    (void)flags; (void)interface; (void)name; (void)type; (void)domain; (void)host;
    (void)port; (void)size; (void)txt; (void)callback; return new_ref(out, 1, context);
}
static DNSServiceErrorType test_browse(DNSServiceRef *out, DNSServiceFlags flags, uint32_t interface,
        const char *type, const char *domain, DNSServiceBrowseReply callback, void *context) {
    (void)flags; (void)interface; (void)type; (void)domain;
    DNSServiceErrorType result = new_ref(out, 2, context);
    ((fake_ref *)*out)->browse = callback; return result;
}
static DNSServiceErrorType test_resolve(DNSServiceRef *out, DNSServiceFlags flags, uint32_t interface,
        const char *name, const char *type, const char *domain, DNSServiceResolveReply callback, void *context) {
    (void)flags; (void)interface; (void)name; (void)type; (void)domain; (void)callback;
    return new_ref(out, 3, context);
}
static DNSServiceErrorType test_update(DNSServiceRef ref, DNSRecordRef record, DNSServiceFlags flags,
        uint16_t size, const void *data, uint32_t ttl) {
    (void)ref; (void)record; (void)flags; (void)size; (void)data; (void)ttl; return 0;
}
static int test_sock(DNSServiceRef ref) { fake_ref *f = (fake_ref *)ref; assert(f->used); return f->fd[0]; }
static void test_deallocate(DNSServiceRef ref) {
    fake_ref *f = (fake_ref *)ref; pthread_mutex_lock(&gate); assert(f->used);
    f->used = 0; close(f->fd[0]); close(f->fd[1]); retired++;
    pthread_cond_broadcast(&condition); pthread_mutex_unlock(&gate);
}
static DNSServiceErrorType test_process(DNSServiceRef ref) {
    fake_ref *f = (fake_ref *)ref; char command; assert(f->used && read(f->fd[0], &command, 1) == 1);
    if (command == 'A') {
        assert(f->browse); f->browse(ref, kDNSServiceFlagsAdd, 1, 0, "remote", LAN_SERVICE, "local.", f->context);
        return 0;
    }
    pthread_mutex_lock(&gate); processing = 1; pthread_cond_broadcast(&condition);
    while (!release_reply) pthread_cond_wait(&condition, &gate);
    pthread_mutex_unlock(&gate);
    return command == 'E' ? kDNSServiceErr_ServiceNotRunning : kDNSServiceErr_PolicyDenied;
}
static int test_poll(struct pollfd *fds, nfds_t count, int timeout) {
    pthread_mutex_lock(&gate); polls++; pthread_cond_broadcast(&condition); pthread_mutex_unlock(&gate);
    return poll(fds, count, timeout);
}
static void await_at_least(const unsigned *value, unsigned target) {
    struct timespec deadline; clock_gettime(CLOCK_REALTIME, &deadline); deadline.tv_sec += 5;
    pthread_mutex_lock(&gate);
    while (*value < target) assert(!pthread_cond_timedwait(&condition, &gate, &deadline));
    pthread_mutex_unlock(&gate);
}
static void start_reply(fake_ref *f, char command) {
    pthread_mutex_lock(&gate); processing = release_reply = 0;
    assert(write(f->fd[1], &command, 1) == 1);
    struct timespec deadline; clock_gettime(CLOCK_REALTIME, &deadline); deadline.tv_sec += 5;
    while (!processing) assert(!pthread_cond_timedwait(&condition, &gate, &deadline));
    pthread_mutex_unlock(&gate);
}
static void finish_reply(void) {
    pthread_mutex_lock(&gate); unsigned next_poll = polls + 1; release_reply = 1;
    pthread_cond_broadcast(&condition); pthread_mutex_unlock(&gate);
    await_at_least(&polls, next_poll);
}
int main(void) {
    setenv("DM_LDN", "1", 1); setenv("DM_LDN_BIND_IP", "127.0.0.1", 1);
    dm_ldn_config config = {.intent.communication_id = DM_GAME_PROGRAM_ID, .capacity = 2};
    dm_ldn_security security = {.size = 16}; dm_ldn_user user = {.name = "lifecycle"};
    assert(!dm_ldn_init() && !dm_ldn_open(1));
    assert(!dm_ldn_create(&config, &security, NULL, &user, 0, NULL));
    await_at_least(&allocated, 1);
    dm_ldn_filter filter = {0}; int count;
    assert(!dm_ldn_scan(NULL, &count, 0, &filter, 0, 0)); await_at_least(&allocated, 2);
    assert(write(fake[1].fd[1], "A", 1) == 1); await_at_least(&allocated, 3);
    start_reply(&fake[0], 'E');
    dm_lan_set_background(1); dm_lan_set_background(0); finish_reply();
    // The old generation's daemon cancellation must not overwrite normal leave.
    dm_lan_status status; dm_lan_status_get(&status);
    assert(status.state == DM_LDN_AP && status.reason == 4);
    await_at_least(&retired, 3);
    assert(!lan.browse && !lan.rooms[0].used);
    assert(allocated == 3); // Foreground alone never starts discovery or a room.
    assert(!dm_ldn_create(&config, &security, NULL, &user, 0, NULL)); await_at_least(&allocated, 4);
    // A daemon failure in the current foreground generation remains an error.
    start_reply(&fake[3], 'E'); finish_reply(); assert(dm_ldn_state() == DM_LDN_ERROR);
    dm_ldn_finalize();
    assert(!dm_ldn_init() && !dm_ldn_open(0));
    assert(!dm_ldn_scan(NULL, &count, 0, &filter, 0, 0)); await_at_least(&allocated, 5);
    // A scan with no admitted session must also wake the worker and retire IPC.
    dm_lan_set_background(1); await_at_least(&retired, 5);
    assert(dm_ldn_scan(NULL, &count, 0, &filter, 0, 0) == DM_LDN_BAD_STATE);
    dm_lan_set_background(0); assert(dm_ldn_state() == DM_LDN_STATION);
    assert(!dm_ldn_scan(NULL, &count, 0, &filter, 0, 0)); await_at_least(&allocated, 6);
    start_reply(&fake[5], 'P'); finish_reply(); assert(dm_ldn_state() == DM_LDN_ERROR);
    dm_ldn_finalize(); assert(allocated == retired);
    puts("LDN discovery: retire background IPC, preserve leave reason, explicit restart and active errors PASS");
    return 0;
}

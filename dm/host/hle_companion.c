// Read-only guest access for companion modules. Kernel reads tolerate concurrent unmapping.
#include "dm.h"
#include "companion.h"
#include <stdatomic.h>
#include <mach/mach.h>
#include "../third_party/eden_duo/core/mods/dsmod_module_abi.h"
#include <pthread.h>
static _Atomic int companion_ready;
static dm_companion_guest companion_guest;
uint64_t dm_companion_title_id(void) { return DM_GAME_PROGRAM_ID; }
void dm_guest_heap_bounds(uint64_t *begin,uint64_t *end);
void dm_companion_host_ready(void) {
    companion_guest.title_id=DM_GAME_PROGRAM_ID;
    for(int i=0;i<g_nmod;i++)if(!strcmp(g_mod[i].name,"main")){
        companion_guest.main_base=(uintptr_t)g_mod[i].base;companion_guest.main_size=g_mod[i].size;
        strlcpy(companion_guest.build_id,g_mod[i].build_id,sizeof companion_guest.build_id);break;
    }
    atomic_store_explicit(&companion_ready,1,memory_order_release);
}
int dm_companion_guest_info(dm_companion_guest *out) {
    if(!out)return 0;
    memset(out,0,sizeof *out);
    if(!atomic_load_explicit(&companion_ready,memory_order_acquire))return 0;
    *out=companion_guest;
    dm_guest_heap_bounds(&out->heap_begin,&out->heap_end);
    return out->main_base && out->main_size;
}
int dm_companion_guest_mapped(uint64_t at,size_t n) {
    if(!at || !n || n>UINT64_MAX-at)return 0;
    dm_companion_guest g;if(!dm_companion_guest_info(&g))return 0;
    if(at>=g.heap_begin && at<=g.heap_end && n<=g.heap_end-at)return 1;
    return at>=g.main_base && at-g.main_base<=g.main_size && n<=g.main_size-(at-g.main_base);
}
int dm_companion_guest_read(uint64_t at,void *out,size_t n) {
    if(!out || !dm_companion_guest_mapped(at,n))return 0;
    vm_size_t got=0;return vm_read_overwrite(mach_task_self(),(vm_address_t)at,n,(vm_address_t)out,&got)==KERN_SUCCESS && got==n;
}
typedef struct {
    uint64_t address;uint32_t size;uint8_t expect[64],value[64],before[64];
} companion_store;
typedef struct { companion_store ops[32];uint32_t count; } companion_batch;
static struct {uint64_t address;uint32_t size;} main_write_ranges[12];
static unsigned main_write_count;
void dm_companion_guest_main_write_range(uint64_t address,uint32_t size) {
    dm_companion_guest g;
    if(main_write_count>=sizeof(main_write_ranges)/sizeof(main_write_ranges[0]) || !size || size>64 ||
       !dm_companion_guest_info(&g) || address<g.main_base || address-g.main_base>=g.main_size ||
       size>g.main_size-(address-g.main_base))return;
    main_write_ranges[main_write_count].address=address;main_write_ranges[main_write_count++].size=size;
}
static int heap_writable(uint64_t at,uint32_t size) {
    dm_companion_guest g;if(!dm_companion_guest_info(&g))return 0;
    int allowed=at>=g.heap_begin && at<g.heap_end && size<=g.heap_end-at;
    for(unsigned i=0;i<main_write_count;i++)if(at>=main_write_ranges[i].address && at-main_write_ranges[i].address<main_write_ranges[i].size && size<=main_write_ranges[i].size-(at-main_write_ranges[i].address))allowed=1;
    if(!allowed)return 0;
    vm_address_t region=at;vm_size_t length=0;mach_port_t object=MACH_PORT_NULL;
    vm_region_basic_info_data_64_t info;mach_msg_type_number_t n=VM_REGION_BASIC_INFO_COUNT_64;
    kern_return_t r=vm_region_64(mach_task_self(),&region,&length,VM_REGION_BASIC_INFO_64,(vm_region_info_t)&info,&n,&object);
    if(object)mach_port_deallocate(mach_task_self(),object);
    return r==KERN_SUCCESS && at>=region && at-region<length && size<=length-(at-region) && (info.protection&(VM_PROT_READ|VM_PROT_WRITE))==(VM_PROT_READ|VM_PROT_WRITE);
}
static int apply_batch(void *context) {
    companion_batch *b=context;
    for(uint32_t i=0;i<b->count;i++){
        companion_store *p=&b->ops[i];vm_size_t got=0;
        if(!heap_writable(p->address,p->size) || vm_read_overwrite(mach_task_self(),p->address,p->size,(vm_address_t)p->before,&got)!=KERN_SUCCESS || got!=p->size || memcmp(p->before,p->expect,p->size))return 0;
    }
    // All guest VM mutation is stopped and every byte was checked writable above.
    // Use CPU stores, as guest code does, rather than a VM map-copy operation.
    // There are no fallible operations after the first store.
    for(uint32_t i=0;i<b->count;i++){
        companion_store *p=&b->ops[i];
        volatile uint8_t *out=(volatile uint8_t *)(uintptr_t)p->address;
        for(uint32_t j=0;j<p->size;j++)out[j]=p->value[j];
    }
    return 1;
}
int dm_companion_guest_write_batch(const dm_companion_write_op *ops,uint32_t count) {
    if(!ops || !count || count>32)return 0;
    companion_batch batch={.count=count};
    for(uint32_t i=0;i<count;i++){
        const dm_companion_write_op *p=&ops[i];
        if(!p->size || p->size>64 || !p->expect || !p->value || p->address>UINT64_MAX-p->size || !heap_writable(p->address,p->size))return 0;
        for(uint32_t j=0;j<i;j++)if(p->address<batch.ops[j].address+batch.ops[j].size && batch.ops[j].address<p->address+p->size)return 0;
        batch.ops[i].address=p->address;batch.ops[i].size=p->size;
        memcpy(batch.ops[i].expect,p->expect,p->size);memcpy(batch.ops[i].value,p->value,p->size);
    }
    return dm_guest_transaction(apply_batch,&batch);
}

// No caller-owned pointers survive enqueue. Only this module's executable main
// mapping is callable; host functions, heap data and foreign modules are refused.
typedef struct { EdenDsmodGuestCall call;uint64_t generation,deadline; } companion_call;
static pthread_mutex_t call_mu=PTHREAD_MUTEX_INITIALIZER;
static companion_call calls[32];
static EdenDsmodGuestResult results[32];
static unsigned call_begin,call_count,result_begin,result_count,call_inflight;
static uint64_t call_generation,call_serial;
static _Atomic int calls_enabled;
static _Thread_local int in_guest_call;
static int call_target(uint64_t target) {
    dm_companion_guest g;
    if((target&3) || !dm_companion_guest_info(&g) || target<g.main_base || target-g.main_base>=g.main_size)return 0;
    vm_address_t at=target;vm_size_t length=0;mach_port_t object=MACH_PORT_NULL;
    vm_region_basic_info_data_64_t info;mach_msg_type_number_t n=VM_REGION_BASIC_INFO_COUNT_64;
    kern_return_t r=vm_region_64(mach_task_self(),&at,&length,VM_REGION_BASIC_INFO_64,(vm_region_info_t)&info,&n,&object);
    if(object)mach_port_deallocate(mach_task_self(),object);
    return r==KERN_SUCCESS && at<=target && target-at<length && (info.protection&VM_PROT_EXECUTE);
}
void dm_companion_guest_calls_enabled(int enabled) {
    pthread_mutex_lock(&call_mu);
    atomic_store(&calls_enabled,enabled!=0);++call_generation;
    call_begin=call_count=result_begin=result_count=0;
    pthread_mutex_unlock(&call_mu);
}
uint64_t dm_companion_guest_queue(const EdenDsmodGuestCall *c) {
    if(!atomic_load(&calls_enabled) || !c || c->struct_size!=sizeof *c || c->flags>1 || !call_target(c->target))return 0;
    pthread_mutex_lock(&call_mu);uint64_t id=0;
    if(atomic_load(&calls_enabled) && call_count+result_count+call_inflight<32){
        companion_call *q=&calls[(call_begin+call_count++)%32];q->call=*c;
        q->call.request_id=id=++call_serial;q->generation=call_generation;q->deadline=now_ns()+UINT64_C(2000000000);
    }
    pthread_mutex_unlock(&call_mu);return id;
}
int dm_companion_guest_result(EdenDsmodGuestResult *r) {
    if(!r || r->struct_size!=sizeof *r)return 0;
    pthread_mutex_lock(&call_mu);int ok=result_count!=0;
    if(ok){*r=results[result_begin];result_begin=(result_begin+1)%32;--result_count;}
    pthread_mutex_unlock(&call_mu);return ok;
}
void dm_companion_guest_dispatch(void) {
    if(in_guest_call || !atomic_load(&calls_enabled) || !dm_thread_is_main())return;
    companion_call q;int have=0;
    pthread_mutex_lock(&call_mu);
    if(call_count){q=calls[call_begin];call_begin=(call_begin+1)%32;--call_count;++call_inflight;have=1;}
    pthread_mutex_unlock(&call_mu);if(!have)return;
    EdenDsmodGuestResult r={.struct_size=sizeof r,.request_id=q.call.request_id,.flags=1};
    if(q.deadline>=now_ns() && call_target(q.call.target)){
        pthread_mutex_lock(&call_mu);int live=atomic_load(&calls_enabled) && q.generation==call_generation;pthread_mutex_unlock(&call_mu);
        if(live){
            in_guest_call=1;
            uint64_t (*fn)(uint64_t,uint64_t,uint64_t,uint64_t,uint64_t,uint64_t,uint64_t,uint64_t)=(void *)(uintptr_t)q.call.target;
            uint64_t *a=q.call.args;
            if(q.call.flags==1){
                // Apple companion extension: args[6:8] carry IEEE float bits for
                // an ARM64 homogeneous float pair (e.g. a game tile Vector2).
                float x,y;uint32_t xb=(uint32_t)a[6],yb=(uint32_t)a[7];memcpy(&x,&xb,4);memcpy(&y,&yb,4);
                uint64_t (*fp)(uint64_t,uint64_t,uint64_t,uint64_t,uint64_t,uint64_t,float,float)=(void *)(uintptr_t)q.call.target;
                r.integer=(int64_t)fp(a[0],a[1],a[2],a[3],a[4],a[5],x,y);
            }else r.integer=(int64_t)fn(a[0],a[1],a[2],a[3],a[4],a[5],a[6],a[7]);
            r.address=(uint64_t)r.integer;r.flags=0;
            in_guest_call=0;
        }
    }
    pthread_mutex_lock(&call_mu);
    --call_inflight;
    if(q.generation==call_generation && result_count<32){results[(result_begin+result_count++)%32]=r;}
    pthread_mutex_unlock(&call_mu);
}

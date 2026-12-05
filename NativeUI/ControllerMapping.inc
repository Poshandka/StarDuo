// Included by DmGamepad alongside its raw physical state. All live state below
// shares g_mu with that state, so each published sample uses one complete map.
static void publish(void);
static NSString *const controllerMappingKey=@"Stardew.PhysicalButtonMap.v1";
// Keep the saved source slots (east, south, north, west) and the LAN protocol.
// The PC host decodes the first four packet bits as XNA A, B, Y, X.
static const uint8_t xboxTargets[B_N]={
    B_B,B_A,B_X,B_Y,B_LS,B_RS,B_L,B_R,B_ZL,B_ZR,B_PLUS,B_MINUS,B_LEFT,B_UP,B_RIGHT,B_DOWN
};
static NSString *const xboxGameLabels[B_N]={
    @"A",@"B",@"Y",@"X",@"LS",@"RS",@"LB",@"RB",@"LT",@"RT",@"Menu",@"View"
};
static uint8_t controllerTargets[B_N];
static BOOL leftNeedsCenter, rightNeedsCenter;
static unsigned mappingEditors;
static uint64_t blockedUntilRelease;

static void loadControllerMapping(void) {
    static dispatch_once_t once;
    dispatch_once(&once,^{
        memcpy(controllerTargets,xboxTargets,sizeof controllerTargets);
        NSData *saved=[NSUserDefaults.standardUserDefaults dataForKey:controllerMappingKey];
        if(saved.length!=B_N)return;
        const uint8_t *targets=saved.bytes;
        unsigned used=0;
        for(int i=0;i<B_N;i++){
            unsigned target=targets[i];
            if(target==B_N)continue; // Unassigned buttons can repeat.
            if(target>B_N || (used&(1u<<target)))return;
            used|=1u<<target;
        }
        memcpy(controllerTargets,targets,B_N);
    });
}

int starduo_controller_default_target(int source) {
    return source>=0 && source<B_N ? xboxTargets[source] : B_N;
}

NSString *starduo_controller_game_label(int target) {
    return target>=0 && target<B_N ? xboxGameLabels[target] : nil;
}

int starduo_controller_target(int source) {
    if(source<0 || source>=B_N)return B_N;
    loadControllerMapping();
    pthread_mutex_lock(&g_mu);
    int target=controllerTargets[source];
    pthread_mutex_unlock(&g_mu);
    return target;
}

// The editor writes on the main thread. Keep preferences I/O outside the input lock.
static void saveControllerMappingAndUnlock(void) {
    BOOL isDefault=memcmp(controllerTargets,xboxTargets,sizeof controllerTargets)==0;
    NSData *saved=isDefault?nil:[NSData dataWithBytes:controllerTargets length:B_N];
    blockedUntilRelease|=g_pad_btn;
    pthread_mutex_unlock(&g_mu);
    if(saved)[NSUserDefaults.standardUserDefaults setObject:saved forKey:controllerMappingKey];
    else [NSUserDefaults.standardUserDefaults removeObjectForKey:controllerMappingKey];
    publish();
}

void starduo_controller_bind(int source,int target) {
    if(source<0 || source>=B_N || target<0 || target>B_N)return;
    loadControllerMapping();
    pthread_mutex_lock(&g_mu);
    uint8_t old=controllerTargets[source];
    if(old==target){pthread_mutex_unlock(&g_mu);return;}
    if(target!=B_N){
        for(int i=0;i<B_N;i++)if(controllerTargets[i]==target){controllerTargets[i]=old;break;}
    }
    controllerTargets[source]=target;
    saveControllerMappingAndUnlock();
}

void starduo_controller_restore(void) {
    loadControllerMapping();
    pthread_mutex_lock(&g_mu);
    memcpy(controllerTargets,xboxTargets,sizeof controllerTargets);
    saveControllerMappingAndUnlock();
}

void starduo_controller_editor_visible(bool visible) {
    loadControllerMapping();
    pthread_mutex_lock(&g_mu);
    if(visible)mappingEditors++;else if(mappingEditors)mappingEditors--;
    blockedUntilRelease|=g_pad_btn;
    leftNeedsCenter=tilted(g_pad_lx,g_pad_ly);
    rightNeedsCenter=tilted(g_pad_rx,g_pad_ry);
    pthread_mutex_unlock(&g_mu);
    publish();
}

static uint64_t mapPadButtons(uint64_t raw,const uint8_t targets[B_N]) {
    uint64_t mapped=0;
    for(int i=0;raw && i<B_N;i++,raw>>=1){
        if((raw&1) && targets[i]!=B_N)mapped|=UINT64_C(1)<<targets[i];
    }
    return mapped;
}

static uint64_t mappedControllerLocked(int32_t *lx,int32_t *ly,int32_t *rx,int32_t *ry) {
    loadControllerMapping();
    if(mappingEditors){
        blockedUntilRelease=g_pad_btn;
        *lx=*ly=*rx=*ry=0;
        return 0;
    }
    if(leftNeedsCenter){leftNeedsCenter=tilted(*lx,*ly);*lx=*ly=0;}
    if(rightNeedsCenter){rightNeedsCenter=tilted(*rx,*ry);*rx=*ry=0;}
    blockedUntilRelease&=g_pad_btn;
    return mapPadButtons(g_pad_btn&~blockedUntilRelease,controllerTargets);
}

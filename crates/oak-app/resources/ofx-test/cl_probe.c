/* Linux test loader. No device or runtime dependencies. */
#ifdef NO_PLATFORM
int clGetPlatformIDs(unsigned int size, void **ids, unsigned int *count) {
    (void)size;
    (void)ids;
    (void)count;
    return -1001; /* CL_PLATFORM_NOT_FOUND_KHR */
}
#else
int missing_opencl_api(void) { return 0; }
#endif
